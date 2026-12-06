using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using R3;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels;
using TransportX.WorldEditor.ViewModels.Dock;
using TransportX.WorldEditor.ViewModels.Editors;
using TransportX.WorldEditor.Views.Controls;
using TransportX.WorldEditor.Views.Editors;
using TransportX.WorldEditor.Views.Tools;
using Xunit;

namespace TransportX.WorldEditor.Tests.ViewModels;

public sealed class Phase2ViewModelsTests
{
    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"txwe_p2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Fact]
    public void CreateNewWorld_EditWorldSettingsJapanese_UndoRedoAndSave_RoundTripsCleanly()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "TestAuthor", "YotsubaBus", "Initial Title", "Desc");

            Assert.True(shell.HasOpenProject.Value);
            Assert.DoesNotContain(shell.Workspace.ValidationIssues.Value, i => i.Severity == ValidationSeverity.Error);

            WorldSettingsDocumentViewModel? settings = shell.OpenWorldSettings();
            Assert.NotNull(settings);

            // Japanese UI / MS-IME input simulation
            settings!.WorldTitle.Value = "四葉台バス路線";
            Assert.Equal("四葉台バス路線", project.WorldInfo.Title);
            Assert.True(shell.IsDirty.Value);
            Assert.Contains("*", shell.WindowTitle.Value, StringComparison.Ordinal);

            // Manifest add with Undo/Redo
            settings.NewDependencyPath.Value = "$(plugins)CustomExt.dll";
            settings.AddDependencyCommand.Execute(Unit.Default);
            Assert.Contains("$(plugins)CustomExt.dll", project.Manifest.Dependencies);

            // Init TrafficType addition
            settings.NewTrafficTypeKey.Value = "ExpressBuses";
            settings.NewTrafficTypeName.Value = "急行バス";
            settings.NewTrafficTypeColor.Value = "#0088FF";
            settings.AddTrafficTypeCommand.Execute(Unit.Default);
            Assert.Contains(project.Init.LaneTraffic.Types, t => t.Key == "ExpressBuses");

            // Undo & Redo checks
            Assert.True(shell.CanUndo.Value);
            shell.UndoCommand.Execute(Unit.Default); // undo AddTrafficType
            Assert.DoesNotContain(project.Init.LaneTraffic.Types, t => t.Key == "ExpressBuses");
            Assert.True(shell.CanRedo.Value);
            shell.RedoCommand.Execute(Unit.Default); // redo AddTrafficType
            Assert.Contains(project.Init.LaneTraffic.Types, t => t.Key == "ExpressBuses");

            // Save clears dirty files and persists Japanese title
            shell.SaveCommand.Execute(Unit.Default);
            Assert.False(shell.IsDirty.Value);
            Assert.Empty(project.DirtyFiles);

            WorldProjectLoadResult reloaded = WorldProjectStorage.Load(project.WorldInfoFilePath);
            Assert.Equal("四葉台バス路線", reloaded.Project.WorldInfo.Title);
            Assert.Contains("$(plugins)CustomExt.dll", reloaded.Project.Manifest.Dependencies);
            Assert.Contains(reloaded.Project.Init.LaneTraffic.Types, t => t.Key == "ExpressBuses" && t.DisplayName == "急行バス");
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void ModelAndSoundListEditors_CrudAndValidationGuards_WorkWithUndoRedo()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "AssetsTest", "Assets Test", "");

            AssetBrowserEntry? modelsAsset = shell.AssetBrowserTool.Items.FirstOrDefault(i => i.Kind == AssetBrowserItemKind.ModelList);
            AssetBrowserEntry? soundsAsset = shell.AssetBrowserTool.Items.FirstOrDefault(i => i.Kind == AssetBrowserItemKind.SoundList);
            Assert.NotNull(modelsAsset);
            Assert.NotNull(soundsAsset);

            // Open ModelList tab & reuse same instance on second open
            EditorDocumentBase? doc1 = shell.OpenAsset(modelsAsset!);
            EditorDocumentBase? doc2 = shell.OpenAsset(modelsAsset!);
            Assert.Same(doc1, doc2);

            ModelListEditorDocumentViewModel modelsVm = Assert.IsType<ModelListEditorDocumentViewModel>(doc1);
            modelsVm.AddEntryCommand.Execute(Unit.Default);
            Assert.Single(modelsVm.Entries);
            Assert.NotNull(modelsVm.SelectedRow.Value);

            modelsVm.EntryKey.Value = "BusStopSign";
            modelsVm.SelectedColliderKind.Value = ModelColliderKind.ConvexHull;
            Assert.Contains("$ConvexHull", modelsVm.LiveTsvPreview.Value, StringComparison.Ordinal);

            // NONE model with ConvexHull triggers error banner
            modelsVm.IsNoneModel.Value = true;
            Assert.True(modelsVm.HasNoneModelError.Value);

            modelsVm.IsNoneModel.Value = false;
            modelsVm.ModelPath.Value = "Models/BusStop.glb";
            modelsVm.SelectedColliderKind.Value = ModelColliderKind.ClosedModel;
            modelsVm.CollisionModelPath.Value = "Models/BusStop_COL.glb";
            Assert.True(modelsVm.HasUppercaseCollisionPathWarning.Value);

            // Undo reverts uppercase path / NONE change cleanly
            shell.UndoCommand.Execute(Unit.Default);
            Assert.Single(modelsVm.Entries);

            // SoundList CRUD
            EditorDocumentBase? sdoc = shell.OpenAsset(soundsAsset!);
            SoundListEditorDocumentViewModel soundsVm = Assert.IsType<SoundListEditorDocumentViewModel>(sdoc);
            soundsVm.AddCommand.Execute(Unit.Default);
            Assert.Single(soundsVm.Entries);
            soundsVm.EntryKey.Value = "EngineIdle";
            soundsVm.EntryPath.Value = "Sounds/engine.wav";
            Assert.Single(project.SoundLists.Values.First().Entries);
            Assert.Equal("EngineIdle", project.SoundLists.Values.First().Entries[0].Key);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal("Sounds/Sound_001.wav", project.SoundLists.Values.First().Entries[0].RelativePath);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void EnvironmentAndLaneLayoutEditors_MirrorPreviewAndUndoWork()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "RoadNet", "RoadNet", "");

            AssetBrowserEntry? envAsset = shell.AssetBrowserTool.Items.FirstOrDefault(i => i.Kind == AssetBrowserItemKind.Environment);
            Assert.NotNull(envAsset);
            EnvironmentEditorDocumentViewModel envVm = Assert.IsType<EnvironmentEditorDocumentViewModel>(shell.OpenAsset(envAsset!));

            envVm.IblIntensity.Value = 1.75;
            envVm.BloomIntensity.Value = 0.65;
            EnvironmentProfileDocument envDoc = project.Environments.Values.First();
            Assert.Equal(1.75f, envDoc.Ibl.Intensity, 3);
            Assert.Equal(0.65f, envDoc.Bloom.Intensity, 3);

            // Create new LaneLayout via AssetBrowser
            shell.AssetBrowserTool.NewResourceKey.Value = "BusPriority4";
            shell.AssetBrowserTool.CreateLaneLayoutCommand.Execute(Unit.Default);
            Assert.True(project.LaneLayouts.ContainsKey("BusPriority4"));

            AssetBrowserEntry? layoutEntry = shell.AssetBrowserTool.Items.FirstOrDefault(
                i => i.Kind == AssetBrowserItemKind.LaneLayout && i.Key == "BusPriority4");
            Assert.NotNull(layoutEntry);

            LaneLayoutEditorDocumentViewModel layoutVm = Assert.IsType<LaneLayoutEditorDocumentViewModel>(shell.OpenAsset(layoutEntry!));
            Assert.Equal(4, layoutVm.Lanes.Count);
            Assert.Equal(4, layoutVm.MirrorLanes.Count);

            Assert.True(layoutVm.IsSelfConnectable.Value);
            float originalX = layoutVm.Lanes[1].X;
            layoutVm.SelectLaneIndex(1);
            layoutVm.MoveLaneFromCanvas(1, -2.5f, -0.15f);

            // CreateOpposition() reverses index order (lane #1 -> mirror #2) and negates X
            Assert.Equal(-2.5f, layoutVm.Lanes[1].X, 2);
            Assert.Equal(2.5f, layoutVm.MirrorLanes[2].X, 2);
            Assert.False(layoutVm.IsSelfConnectable.Value);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(originalX, layoutVm.Lanes[1].X, 2);
            Assert.True(layoutVm.IsSelfConnectable.Value);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void CrossSectionEditor_VertexNormalDragAndMixedColliderGuard_WorkWithDiagnostics()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "CrossSec", "CrossSec", "");

            AssetBrowserEntry? csListEntry = shell.AssetBrowserTool.Items.FirstOrDefault(i => i.Kind == AssetBrowserItemKind.CrossSectionList);
            Assert.NotNull(csListEntry);
            CrossSectionListEditorDocumentViewModel csListVm = Assert.IsType<CrossSectionListEditorDocumentViewModel>(shell.OpenAsset(csListEntry!));
            csListVm.AddEntryCommand.Execute(Unit.Default);
            csListVm.EntryKey.Value = "StandardRoad";
            Assert.True(project.CrossSections.ContainsKey("StandardRoad"));

            CrossSectionEditorDocumentViewModel? csVm = shell.OpenCrossSectionEditor("StandardRoad");
            Assert.NotNull(csVm);
            Assert.False(csVm!.HasColliderConflictError.Value);

            // Drag vertex & normal on canvas
            csVm.SelectVertexIndex(0);
            csVm.MoveVertexFromCanvas(0, -4.5f, -0.25f);
            csVm.SetVertexNormalFromCanvas(0, 1.0f, 1.0f);
            CrossSectionDocument csDoc = project.CrossSections["StandardRoad"];
            Assert.Equal(-4.5f, csDoc.Vertices[0].X, 2);
            float normalLen = float.Sqrt(csDoc.Vertices[0].NormalX * csDoc.Vertices[0].NormalX + csDoc.Vertices[0].NormalY * csDoc.Vertices[0].NormalY);
            Assert.InRange(normalLen, 0.99f, 1.01f);

            // Add 2nd ColliderMaterial and second Surface using it -> live error banner + DiagnosticsPanel updates
            csVm.AddColliderMaterialCommand.Execute(Unit.Default);
            string secondColName = csVm.ColliderMaterials[1].Name;
            csVm.AddSurfaceCommand.Execute(Unit.Default);
            csVm.SelectedSurface.Value = csVm.Surfaces[1];
            csVm.SurfaceColliderOption.Value = secondColName;

            Assert.True(csVm.HasColliderConflictError.Value);
            Assert.Contains(
                shell.DiagnosticsTool.Items,
                d => d.Message.Contains("CROSS_SECTION_MIXED_COLLIDER_MATERIALS", StringComparison.Ordinal));

            // Undo clears the conflicting collider material assignment
            shell.UndoCommand.Execute(Unit.Default);
            Assert.False(csVm.HasColliderConflictError.Value);

            // 2D / 3D preview toggle & options on CrossSectionEditor
            int previewVerBefore = csVm.PreviewVersion.Value;
            Assert.False(csVm.Is3DPreviewMode.Value);
            csVm.SwitchTo3DPreviewCommand.Execute(Unit.Default);
            Assert.True(csVm.Is3DPreviewMode.Value);
            csVm.UseCurvedPreview.Value = true;
            csVm.Show3DColliderOverlay.Value = true;
            bool resetRaised = false;
            csVm.Reset3DCameraRequested += () => resetRaised = true;
            csVm.Reset3DPreviewCameraCommand.Execute(Unit.Default);
            Assert.True(resetRaised);
            csVm.MoveVertexFromCanvas(0, -4.0f, -0.25f);
            Assert.True(previewVerBefore < csVm.PreviewVersion.Value);
            csVm.SwitchTo2DPreviewCommand.Execute(Unit.Default);
            Assert.False(csVm.Is3DPreviewMode.Value);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void OpenDefaultModelAndSoundListCommands_AndBasicSampleFallback_LoadAndActivateTabsCleanly()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            shell.CreateAndActivateWorld(tempDir, "Author", "QuickNav", "QuickNav", "");

            shell.OpenModelListCommand.Execute(Unit.Default);
            ModelListEditorDocumentViewModel modelsTab = Assert.IsType<ModelListEditorDocumentViewModel>(
                shell.DockFactory.DocumentDock!.ActiveDockable);
            Assert.Contains("Models.txt", modelsTab.Title, StringComparison.Ordinal);

            shell.OpenSoundListCommand.Execute(Unit.Default);
            SoundListEditorDocumentViewModel soundsTab = Assert.IsType<SoundListEditorDocumentViewModel>(
                shell.DockFactory.DocumentDock!.ActiveDockable);
            Assert.Contains("Sounds.txt", soundsTab.Title, StringComparison.Ordinal);

            // Re-activating existing ModelList switches ActiveDockable back cleanly
            shell.OpenModelListCommand.Execute(Unit.Default);
            Assert.Same(modelsTab, shell.DockFactory.DocumentDock!.ActiveDockable);

            // Empty-state watermark flags follow actual entry count rather than SelectedRow
            Assert.True(modelsTab.HasNoEntries.Value);
            modelsTab.AddEntryCommand.Execute(Unit.Default);
            Assert.False(modelsTab.HasNoEntries.Value);
            modelsTab.RemoveEntryCommand.Execute(Unit.Default);
            Assert.True(modelsTab.HasNoEntries.Value);

            Assert.True(soundsTab.HasNoEntries.Value);
            soundsTab.AddCommand.Execute(Unit.Default);
            Assert.False(soundsTab.HasNoEntries.Value);
            soundsTab.RemoveCommand.Execute(Unit.Default);
            Assert.True(soundsTab.HasNoEntries.Value);

            // Opening BasicSample verifies asset lists, lane layouts, environments, and props load cleanly
            string? repoRoot = FindRepoRoot();
            if (repoRoot is not null)
            {
                string basicSampleXml = Path.Combine(
                    repoRoot,
                    "external",
                    "TransportX",
                    "_out",
                    "Data",
                    "Automatic9045.BasicSample.xml");

                if (File.Exists(basicSampleXml))
                {
                    WorldProjectLoadResult sampleLoad = shell.OpenWorldFromPath(basicSampleXml);
                    WorldProject sample = sampleLoad.Project;

                    Assert.NotEmpty(sample.ModelLists);
                    Assert.NotEmpty(sample.LaneLayouts);
                    Assert.NotEmpty(sample.Environments);
                    Assert.NotEmpty(sample.Placement.Props);
                    Assert.Contains(shell.AssetBrowserTool.Items, i => i.Kind == AssetBrowserItemKind.ModelList);

                    ModelListEditorDocumentViewModel? sampleModels = shell.OpenDefaultModelList();
                    Assert.NotNull(sampleModels);
                    Assert.NotEmpty(sampleModels!.Entries);
                    Assert.False(sampleModels.HasNoEntries.Value);
                    Assert.Same(sampleModels, shell.DockFactory.DocumentDock!.ActiveDockable);
                }
            }
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void ViewLocator_DoesNotImplementRecyclingTemplate_AndMatchesAllDockViewModels()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            shell.CreateAndActivateWorld(tempDir, "Author", "LocatorWorld", "Locator", "");

            ViewLocator locator = new();
            Assert.IsNotAssignableFrom<Avalonia.Controls.Templates.IRecyclingDataTemplate>(locator);

            Assert.True(locator.Match(shell.ViewportDocument));
            Assert.True(locator.Match(shell.SceneHierarchyTool));
            Assert.True(locator.Match(shell.AssetBrowserTool));
            Assert.True(locator.Match(shell.InspectorTool));
            Assert.True(locator.Match(shell.DiagnosticsTool));
            Assert.True(locator.Match(new TimelineToolViewModel()));

            ModelListEditorDocumentViewModel? models = shell.OpenDefaultModelList();
            SoundListEditorDocumentViewModel? sounds = shell.OpenDefaultSoundList();
            CrossSectionListEditorDocumentViewModel? csList = shell.OpenDefaultCrossSectionList();
            EnvironmentEditorDocumentViewModel? env = shell.OpenDefaultEnvironment();
            WorldSettingsDocumentViewModel? settings = shell.OpenWorldSettings();

            Assert.NotNull(models);
            Assert.NotNull(sounds);
            Assert.NotNull(csList);
            Assert.NotNull(env);
            Assert.NotNull(settings);

            Assert.True(locator.Match(models));
            Assert.True(locator.Match(sounds));
            Assert.True(locator.Match(csList));
            Assert.True(locator.Match(env));
            Assert.True(locator.Match(settings));
            Assert.False(locator.Match("unexpected"));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void AssetBrowser_SeparatesTabs_CreatesMultipleLists_AndDeletesWithUndoAndTabClose()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new MainWindowViewModel();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "AssetTabsWorld", "AssetTabs", "");
            AssetBrowserToolViewModel browser = shell.AssetBrowserTool;

            Assert.Equal(2, browser.BasicItems.Count); // WorldSettings + Environment
            Assert.Single(browser.ModelListItems);
            Assert.Single(browser.SoundListItems);
            Assert.Single(browser.CrossSectionListItems);
            Assert.Single(browser.LaneLayoutItems);

            // Creating an extra ModelList via Tab 1 (モデル)
            browser.SelectedTabIndex.Value = 1;
            Assert.True(browser.CanCreateForActiveTab.Value);
            browser.NewResourceKey.Value = "Models_Sub";
            browser.CreateActiveResourceCommand.Execute(Unit.Default);

            Assert.Equal(2, project.ModelLists.Count);
            Assert.Equal(2, browser.ModelListItems.Count);
            ModelListEditorDocumentViewModel subDoc = Assert.IsType<ModelListEditorDocumentViewModel>(
                shell.DockFactory.DocumentDock!.ActiveDockable);
            Assert.Equal("Doc_Models_Models_Sub.txt", subDoc.Id);

            // WorldSettings cannot be deleted
            AssetBrowserEntry wsEntry = Assert.Single(browser.BasicItems, i => i.Kind == AssetBrowserItemKind.WorldSettings);
            browser.SelectedItem.Value = wsEntry;
            Assert.False(browser.CanDeleteSelected.Value);

            // Deleting Models_Sub.txt closes its open tab and supports Undo
            AssetBrowserEntry subEntry = Assert.Single(browser.ModelListItems, i => i.RelativePath == "Models_Sub.txt");
            browser.SelectedItem.Value = subEntry;
            Assert.True(browser.CanDeleteSelected.Value);
            browser.DeleteSelectedCommand.Execute(Unit.Default);

            Assert.Single(project.ModelLists);
            Assert.Single(browser.ModelListItems);
            Assert.DoesNotContain(
                shell.DockFactory.DocumentDock!.VisibleDockables!,
                d => string.Equals(d.Id, "Doc_Models_Models_Sub.txt", StringComparison.Ordinal));

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(2, project.ModelLists.Count);
            Assert.Equal(2, browser.ModelListItems.Count);

            // Deleting LaneLayout works with Undo
            AssetBrowserEntry layoutEntry = Assert.Single(browser.LaneLayoutItems);
            browser.SelectedItem.Value = layoutEntry;
            Assert.True(browser.CanDeleteSelected.Value);
            browser.DeleteSelectedCommand.Execute(Unit.Default);
            Assert.Empty(project.LaneLayouts);
            Assert.Empty(browser.LaneLayoutItems);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Single(project.LaneLayouts);
            Assert.Single(browser.LaneLayoutItems);

            // Create a 2nd LaneLayout, edit and delete both, then SaveAll -> DirtyFiles and '*' must clear
            browser.SelectedTabIndex.Value = 3;
            browser.NewResourceKey.Value = "Layout2";
            browser.CreateActiveResourceCommand.Execute(Unit.Default);
            shell.SaveAllCommand.Execute(Unit.Default);
            Assert.Empty(project.DirtyFiles);
            Assert.Empty(shell.InspectorTool.DirtyFilesList);
            Assert.False(shell.IsDirty.Value);

            foreach (AssetBrowserEntry entry in browser.LaneLayoutItems.ToList())
            {
                browser.SelectedItem.Value = entry;
                browser.DeleteSelectedCommand.Execute(Unit.Default);
            }

            Assert.True(shell.IsDirty.Value);
            Assert.NotEmpty(shell.InspectorTool.DirtyFilesList);
            Assert.Contains("*", shell.WindowTitle.Value, StringComparison.Ordinal);

            shell.SaveAllCommand.Execute(Unit.Default);
            Assert.Empty(project.DirtyFiles);
            Assert.Empty(shell.InspectorTool.DirtyFilesList);
            Assert.False(shell.IsDirty.Value);
            Assert.DoesNotContain("*", shell.WindowTitle.Value, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Editors_TypingKeystrokesPreservesSelectionAndSpaces_AndSyncsMetallicRoughnessNumeric()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "EditFocusWorld", "EditFocus", "");

            ModelListEditorDocumentViewModel? models = shell.OpenDefaultModelList();
            Assert.NotNull(models);
            models!.AddEntryCommand.Execute(Unit.Default);
            ModelListRowViewModel? initialRow = models.SelectedRow.Value;
            Assert.NotNull(initialRow);

            List<bool> modelHasSelectionLog = new();
            using IDisposable subModel = models.HasSelection.Subscribe(v => modelHasSelectionLog.Add(v));

            models.EntryKey.Value = "Bus";
            models.EntryKey.Value = "Bus ";
            models.EntryKey.Value = "Bus Pole";

            Assert.DoesNotContain(false, modelHasSelectionLog);
            Assert.Same(initialRow, models.SelectedRow.Value);
            Assert.Equal("Bus Pole", models.SelectedRow.Value!.Key);
            Assert.Equal("Bus Pole", project.ModelLists["Models.txt"].Entries[0].Key);

            models.EntryKey.Value = "Bus Pole ";
            Assert.Equal("Bus Pole ", models.EntryKey.Value);

            SoundListEditorDocumentViewModel? sounds = shell.OpenDefaultSoundList();
            Assert.NotNull(sounds);
            sounds!.AddCommand.Execute(Unit.Default);
            SoundListRowViewModel? soundRow = sounds.SelectedRow.Value;
            Assert.NotNull(soundRow);

            List<bool> soundHasSelectionLog = new();
            using IDisposable subSound = sounds.HasSelection.Subscribe(v => soundHasSelectionLog.Add(v));
            sounds.EntryKey.Value = "Horn ";
            sounds.EntryKey.Value = "Horn A";
            Assert.DoesNotContain(false, soundHasSelectionLog);
            Assert.Same(soundRow, sounds.SelectedRow.Value);
            Assert.Equal("Horn A", project.SoundLists["Sounds.txt"].Entries[0].Key);

            CrossSectionEditorDocumentViewModel? csVm = shell.OpenCrossSectionEditor("Road1L");
            Assert.NotNull(csVm);
            CrossSectionVertexRow? vertexRow = csVm!.SelectedVertex.Value;
            Assert.NotNull(vertexRow);

            List<bool> csVertexSelLog = new();
            using IDisposable subVertex = csVm.HasSelectedVertex.Subscribe(v => csVertexSelLog.Add(v));
            csVm.VertexKey.Value = "v ";
            csVm.VertexKey.Value = "v curb";
            Assert.DoesNotContain(false, csVertexSelLog);
            Assert.Same(vertexRow, csVm.SelectedVertex.Value);
            Assert.Equal("v curb", project.CrossSections["Road1L"].Vertices[0].Key);

            // Metallic & Roughness numeric inputs stay bidirectionally synced with sliders + Undo/Redo
            CrossSectionMaterialModel? mat = csVm.SelectedMaterial.Value;
            Assert.NotNull(mat);
            float initialRoughness = mat!.Roughness;
            csVm.MaterialMetallicNumeric.Value = 0.65m;
            Assert.Equal(0.65, csVm.MaterialMetallic.Value, 3);
            Assert.Equal(0.65f, mat.Metallic, 3);

            csVm.MaterialRoughness.Value = 0.25;
            Assert.Equal(0.25m, csVm.MaterialRoughnessNumeric.Value);
            Assert.Equal(0.25f, mat.Roughness, 3);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal((decimal)double.Round(initialRoughness, 3), csVm.MaterialRoughnessNumeric.Value);
            Assert.Equal(initialRoughness, csVm.MaterialRoughness.Value, 3);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void AvaloniaUi_TextBoxFocusPreserved_TabItemAndNumericUpDownCompact_UserCodeUsesSyntaxColoredEditor()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDirectory();
        try
        {
            AvaloniaUiTestHost.Run(() =>
            {
                using MainWindowViewModel shell = new();
                WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "AvaloniaUiWorld", "UI", "");

                ModelListEditorDocumentViewModel? modelsVm = shell.OpenDefaultModelList();
                Assert.NotNull(modelsVm);
                modelsVm!.AddEntryCommand.Execute(Unit.Default);

                ModelListEditorView modelView = new()
                {
                    DataContext = modelsVm,
                };

                Window host = new()
                {
                    Width = 960,
                    Height = 640,
                    ShowInTaskbar = false,
                    Opacity = 0,
                    Position = new PixelPoint(-20000, -20000),
                    Content = modelView,
                };

                host.Show();
                Dispatcher.UIThread.RunJobs();

                TextBox? entryKeyBox = modelView.GetVisualDescendants()
                    .OfType<TextBox>()
                    .FirstOrDefault(tb => tb.Text == modelsVm.EntryKey.Value);
                Assert.NotNull(entryKeyBox);

                entryKeyBox!.Focus();
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused, "Expected EntryKey TextBox to be focused initially.");

                // Simulate incremental keystroke typing inside live TextBox
                entryKeyBox.Text = "A";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused, "Expected EntryKey TextBox to stay focused after 'A'.");

                entryKeyBox.Text = "AB ";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused, "Expected EntryKey TextBox to stay focused after 'AB '.");
                Assert.Equal("AB ", entryKeyBox.Text);

                entryKeyBox.Text = "AB 1";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused, "Expected EntryKey TextBox to stay focused after 'AB 1'.");
                Assert.Equal("AB 1", project.ModelLists["Models.txt"].Entries[0].Key);

                // Verify CrossSectionEditorView TabItem FontSize & compact NumericUpDown spinner RepeatButton width
                CrossSectionEditorDocumentViewModel? csVm = shell.OpenCrossSectionEditor("Road1L");
                Assert.NotNull(csVm);
                CrossSectionEditorView csView = new()
                {
                    DataContext = csVm,
                };
                host.Content = csView;
                Dispatcher.UIThread.RunJobs();

                TabItem? surfaceTab = csView.GetVisualDescendants().OfType<TabItem>().FirstOrDefault();
                Assert.NotNull(surfaceTab);
                Assert.True(surfaceTab!.FontSize <= 14.0, $"Expected TabItem FontSize <= 14, actual={surfaceTab.FontSize}");

                RepeatButton? spinnerBtn = csView.GetVisualDescendants()
                    .OfType<NumericUpDown>()
                    .SelectMany(static n => n.GetVisualDescendants().OfType<RepeatButton>())
                    .FirstOrDefault(static b => 0 < b.Bounds.Width);
                Assert.NotNull(spinnerBtn);
                Assert.True(
                    spinnerBtn!.Bounds.Width <= 18.0,
                    $"Expected RepeatButton width <= 18, actual={spinnerBtn.Bounds.Width}");

                if (spinnerBtn.Content is Control spinnerGlyph)
                {
                    Assert.True(
                        spinnerGlyph.Bounds.Width <= 9.0 && spinnerGlyph.Bounds.Height <= 9.0,
                        $"Expected compact spinner icon <= 9x9, actual={spinnerGlyph.Bounds.Width}x{spinnerGlyph.Bounds.Height}");
                }

                // Verify syntax-highlighted CSharpCodeEditor on all user-code views
                WorldSettingsDocumentViewModel? wsVm = shell.OpenWorldSettings();
                WorldSettingsView wsView = new() { DataContext = wsVm };
                host.Content = wsView;
                Dispatcher.UIThread.RunJobs();
                CSharpCodeEditor? initCodeEditor = wsView.GetVisualDescendants()
                    .OfType<CSharpCodeEditor>()
                    .LastOrDefault();
                Assert.NotNull(initCodeEditor);

                AssetBrowserEntry stEntry = Assert.Single(shell.AssetBrowserTool.SplineTemplateItems);
                SplineTemplateEditorDocumentViewModel stVm = Assert.IsType<SplineTemplateEditorDocumentViewModel>(
                    shell.OpenAsset(stEntry));
                SplineTemplateEditorView stView = new() { DataContext = stVm };
                host.Content = stView;
                Dispatcher.UIThread.RunJobs();
                List<TabItem> stTabs = stView.GetVisualDescendants().OfType<TabItem>().ToList();
                Assert.Equal(3, stTabs.Count);
                stTabs[2].IsSelected = true;
                Dispatcher.UIThread.RunJobs();
                CSharpCodeEditor? tplCodeEditor = stView.GetVisualDescendants()
                    .OfType<CSharpCodeEditor>()
                    .FirstOrDefault();
                Assert.NotNull(tplCodeEditor);

                // Verify InspectorView rotation labels, deferred >= 250m normalization, and MS Gothic PreBuild box
                shell.Workspace.AddPropPlacement(
                    "DefaultProp",
                    new WorldPoseDegreesModel(ChunkIndexModel.Zero, PoseDegreesModel.FromTranslation(10.0, 0.0, 125.0)));

                InspectorView inspView = new() { DataContext = shell.InspectorTool };
                host.Content = inspView;
                Dispatcher.UIThread.RunJobs();

                List<TextBlock> rotLabels = inspView.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Where(static tb => tb.Text is not null && tb.Text.Contains("回転 (° X, Y, Z)", StringComparison.Ordinal))
                    .ToList();
                Assert.NotEmpty(rotLabels);
                Assert.DoesNotContain(
                    inspView.GetVisualDescendants().OfType<TextBlock>(),
                    static tb => tb.Text is not null && tb.Text.Contains("Pitch", StringComparison.Ordinal));

                NumericUpDown? propLocalXNum = inspView.GetVisualDescendants()
                    .OfType<NumericUpDown>()
                    .FirstOrDefault(static n => !n.ShowButtonSpinner && n.Value == 10m);
                Assert.NotNull(propLocalXNum);
                TextBox? propLocalXTextBox = propLocalXNum!.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
                Assert.NotNull(propLocalXTextBox);

                propLocalXTextBox!.Focus();
                Dispatcher.UIThread.RunJobs();

                // Typing "2", "26", "265" must NOT roll chunks repeatedly mid-edit
                propLocalXTextBox.Text = "2";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, project.Placement.Props[0].Chunk.X);

                propLocalXTextBox.Text = "26";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, project.Placement.Props[0].Chunk.X);

                propLocalXTextBox.Text = "265";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, project.Placement.Props[0].Chunk.X);

                // Committing on LostFocus / Enter normalizes ONCE (ChunkX=0 -> ChunkX=1, LocalX=15)
                NumericUpDownCommitBehavior.CommitSource(propLocalXNum);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, project.Placement.Props[0].Chunk.X);
                Assert.Equal(15.0, project.Placement.Props[0].Pose.X, 3);

                CSharpCodeEditor? inspCodeEditor = inspView.GetVisualDescendants()
                    .OfType<CSharpCodeEditor>()
                    .FirstOrDefault();
                Assert.NotNull(inspCodeEditor);

                host.Close();
                Dispatcher.UIThread.RunJobs();
            });
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void BackgroundModels_PlaceEditReorderDelete_SyncsSceneHierarchyInspectorAndWorldCsx()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "BgWorld", "Background Test", "");

            project.ModelLists["Models.txt"].Entries.Add(new ModelListEntry
            {
                Key = "SkyBackdrop",
                ModelPath = "Models/Sky.glb",
                Collider = ModelColliderSpec.NonCollision(),
            });
            project.ModelLists["Models.txt"].Entries.Add(new ModelListEntry
            {
                Key = "MountainsBg",
                ModelPath = "Models/Mountains.glb",
                Collider = ModelColliderSpec.NonCollision(),
            });
            shell.Workspace.ProjectRevision.Value++;

            shell.Workspace.PlacementModelKey.Value = "SkyBackdrop";
            shell.ViewportDocument.PlaceBackgroundCommand.Execute(Unit.Default);
            Assert.Single(project.Placement.BackgroundModels);
            Assert.Equal("SkyBackdrop", project.Placement.BackgroundModels[0]);
            Assert.Equal(0, shell.Workspace.SelectedBackgroundModelIndex.Value);
            Assert.True(shell.InspectorTool.HasSelectedBackground.Value);
            Assert.True(shell.InspectorTool.HasAnySelection.Value);

            shell.Workspace.PlacementModelKey.Value = "MountainsBg";
            shell.InspectorTool.AddNewBackgroundCommand.Execute(Unit.Default);
            Assert.Equal(2, project.Placement.BackgroundModels.Count);
            Assert.Equal(1, shell.Workspace.SelectedBackgroundModelIndex.Value);

            List<SceneItemEntry> bgSceneEntries = shell.SceneHierarchyTool.Items
                .Where(static i => i.Category == "背景")
                .ToList();
            Assert.Equal(2, bgSceneEntries.Count);

            // Reorder #1 -> #0
            shell.InspectorTool.MoveBackgroundUpCommand.Execute(Unit.Default);
            Assert.Equal(new[] { "MountainsBg", "SkyBackdrop" }, project.Placement.BackgroundModels);
            Assert.Equal(0, shell.Workspace.SelectedBackgroundModelIndex.Value);

            // Edit key at #0
            shell.InspectorTool.SelectedBackgroundModelKey.Value = "SkyBackdrop";
            Assert.Equal(new[] { "SkyBackdrop", "SkyBackdrop" }, project.Placement.BackgroundModels);

            // Save and reload World.csx -> Background.Add(...) persists
            shell.SaveAllCommand.Execute(Unit.Default);
            WorldProjectLoadResult reloaded = WorldProjectStorage.Load(project.WorldInfoFilePath);
            Assert.Equal(new[] { "SkyBackdrop", "SkyBackdrop" }, reloaded.Project.Placement.BackgroundModels);

            // Delete #0 and Undo
            shell.InspectorTool.DeleteSelectedBackgroundCommand.Execute(Unit.Default);
            Assert.Single(project.Placement.BackgroundModels);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(2, project.Placement.BackgroundModels.Count);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Editors_MoveUpMoveDownReordering_WorksWithUndoRedo()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "ReorderWorld", "Reorder", "");

            ModelListEditorDocumentViewModel? models = shell.OpenDefaultModelList();
            Assert.NotNull(models);
            models!.AddEntryCommand.Execute(Unit.Default);
            models.AddEntryCommand.Execute(Unit.Default);
            string m1 = project.ModelLists["Models.txt"].Entries[0].Key;
            string m2 = project.ModelLists["Models.txt"].Entries[1].Key;

            models.SelectedRow.Value = models.Entries[1];
            models.MoveUpCommand.Execute(Unit.Default);
            Assert.Equal(m2, project.ModelLists["Models.txt"].Entries[0].Key);
            Assert.Equal(m1, project.ModelLists["Models.txt"].Entries[1].Key);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(m1, project.ModelLists["Models.txt"].Entries[0].Key);
            Assert.Equal(m2, project.ModelLists["Models.txt"].Entries[1].Key);

            SoundListEditorDocumentViewModel? sounds = shell.OpenDefaultSoundList();
            Assert.NotNull(sounds);
            sounds!.AddCommand.Execute(Unit.Default);
            sounds.AddCommand.Execute(Unit.Default);
            string s1 = project.SoundLists["Sounds.txt"].Entries[0].Key;
            string s2 = project.SoundLists["Sounds.txt"].Entries[1].Key;

            sounds.SelectedRow.Value = sounds.Entries[1];
            sounds.MoveUpCommand.Execute(Unit.Default);
            Assert.Equal(s2, project.SoundLists["Sounds.txt"].Entries[0].Key);
            Assert.Equal(s1, project.SoundLists["Sounds.txt"].Entries[1].Key);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(s1, project.SoundLists["Sounds.txt"].Entries[0].Key);
            Assert.Equal(s2, project.SoundLists["Sounds.txt"].Entries[1].Key);

            CrossSectionEditorDocumentViewModel? csVm = shell.OpenCrossSectionEditor("Road1L");
            Assert.NotNull(csVm);
            CrossSectionDocument csDoc = project.CrossSections["Road1L"];
            string v0 = csDoc.Vertices[0].Key;
            string v1 = csDoc.Vertices[1].Key;

            csVm.SelectVertexIndex(1);
            csVm.MoveVertexUpCommand.Execute(Unit.Default);
            Assert.Equal(v1, csDoc.Vertices[0].Key);
            Assert.Equal(v0, csDoc.Vertices[1].Key);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(v0, csDoc.Vertices[0].Key);
            Assert.Equal(v1, csDoc.Vertices[1].Key);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void AssetBrowser_ImportsExistingFilesOutsideAndInsideWorld_ForAllSupportedAssetKinds()
    {
        string worldTempDir = CreateTempDirectory();
        string externalDir = CreateTempDirectory();
        try
        {
            string extModels = Path.Combine(externalDir, "Models_Custom.txt");
            File.WriteAllText(extModels, "BusStop_A\tModels/BusStopA.glb\t$NonCollision\n");

            string extSounds = Path.Combine(externalDir, "Sounds_Custom.txt");
            File.WriteAllText(extSounds, "DoorBell\tSounds/Bell.wav\n");

            string extCrossSectionsList = Path.Combine(externalDir, "CrossSections_Custom.txt");
            File.WriteAllText(extCrossSectionsList, "CustomListRoad\tCrossSections/CustomListRoad.xml\n");

            string extLayout = Path.Combine(externalDir, "CustomArterial.xml");
            File.WriteAllText(extLayout, """
                <?xml version="1.0" encoding="utf-8"?>
                <LaneLayout>
                  <Lane AllowedTrafficKey="AllTraffic" Directions="InOut" X="0" Y="0" LeftWidth="2.5" RightWidth="2.5" />
                </LaneLayout>
                """);

            string extCross = Path.Combine(externalDir, "CurbSidewalk.xml");
            File.WriteAllText(extCross, """
                <?xml version="1.0" encoding="utf-8"?>
                <CrossSection>
                  <Materials>
                    <Material Name="Asphalt">
                      <BaseColor>#404040</BaseColor>
                      <Metallic>0</Metallic>
                      <Roughness>0.8</Roughness>
                    </Material>
                  </Materials>
                  <Vertices>
                    <Vertex Key="L" X="-2" Y="0" U="0" />
                    <Vertex Key="R" X="2" Y="0" U="1" />
                  </Vertices>
                  <Surfaces>
                    <Surface MaterialName="Asphalt">
                      <Vertex Key="L" />
                      <Vertex Key="R" />
                    </Surface>
                  </Surfaces>
                </CrossSection>
                """);

            string extSpline = Path.Combine(externalDir, "RoadTemplateExt.csx");
            SplineTemplateDocument extSplineDoc = new()
            {
                Key = "RoadTemplateExt",
                RelativePath = "Templates/Splines/RoadTemplateExt.csx",
                OutletLayoutKey = "Layout1",
                UserCode = "// custom imported code",
            };
            extSplineDoc.Extrusions.Add(new SplineTemplateExtrusionRule
            {
                Key = "Surface",
                CrossSectionKey = "CurbSidewalk",
                OffsetX = 0,
                OffsetY = 0,
                BaseInterval = 5,
                MaxDeviation = 0.01,
                MaxAngleDeltaDeg = 2,
                VIntervalScale = 1,
                VOffset = 0,
                From = 0,
            });
            File.WriteAllText(extSpline, SplineTemplateCsxSerializer.Generate(extSplineDoc));

            string extEnv = Path.Combine(externalDir, "Environment_Night.xml");
            File.WriteAllText(extEnv, """
                <?xml version="1.0" encoding="utf-8"?>
                <EnvironmentProfile DiffuseTexturePath="SkyNight.dds">
                  <IBL>
                    <Intensity>0.8</Intensity>
                    <Saturation>0.25</Saturation>
                  </IBL>
                  <Exposure>
                    <Key>0.12</Key>
                    <Min>0.01</Min>
                    <Max>5</Max>
                    <DarkAdaptationSpeed>0.5</DarkAdaptationSpeed>
                    <LightAdaptationSpeed>1.5</LightAdaptationSpeed>
                  </Exposure>
                  <ToneMap>
                    <Contrast>1.5</Contrast>
                    <Shoulder>0.977</Shoulder>
                    <MaxLuminance>12</MaxLuminance>
                    <MidtoneScale>1.5</MidtoneScale>
                  </ToneMap>
                  <Bloom>
                    <Threshold>2</Threshold>
                    <Intensity>0.2</Intensity>
                    <Scatter>1</Scatter>
                    <SoftKnee>0.5</SoftKnee>
                    <Tint>#ffffff</Tint>
                  </Bloom>
                </EnvironmentProfile>
                """);

            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(worldTempDir, "Author", "ImportWorld", "Import Test", "");
            AssetBrowserToolViewModel browser = shell.AssetBrowserTool;

            Assert.True(browser.ImportExistingFromFile(1, extModels));
            Assert.True(project.ModelLists.ContainsKey("Models_Custom.txt"));
            Assert.True(File.Exists(Path.Combine(project.WorldDirectory, "Models_Custom.txt")));

            // Re-importing the already registered internal file must not duplicate
            Assert.False(browser.ImportExistingFromFile(1, Path.Combine(project.WorldDirectory, "Models_Custom.txt")));

            Assert.True(browser.ImportExistingFromFile(2, extSounds));
            Assert.True(project.SoundLists.ContainsKey("Sounds_Custom.txt"));

            Assert.True(browser.ImportExistingFromFile(3, extLayout));
            Assert.True(project.LaneLayouts.ContainsKey("CustomArterial"));

            Assert.True(browser.ImportExistingFromFile(4, extCrossSectionsList));
            Assert.True(project.CrossSectionLists.ContainsKey("CrossSections_Custom.txt"));
            Assert.False(browser.ImportExistingFromFile(4, Path.Combine(project.WorldDirectory, "CrossSections_Custom.txt")));

            CrossSectionListEditorDocumentViewModel? csListDoc = shell.OpenDefaultCrossSectionList();
            Assert.NotNull(csListDoc);
            Assert.Equal(1, csListDoc!.ImportXmlFiles(new string[] { extCross }));
            Assert.True(project.CrossSections.ContainsKey("CurbSidewalk"));

            Assert.True(browser.ImportExistingFromFile(5, extSpline));
            Assert.True(project.SplineTemplates.ContainsKey("RoadTemplateExt"));

            Assert.True(browser.ImportExistingFromFile(0, extEnv));
            Assert.Equal("Environment_Night.xml", project.Placement.EnvironmentPath);

            // Undo & Redo works on imported assets
            shell.UndoCommand.Execute(Unit.Default);
            Assert.NotEqual("Environment_Night.xml", project.Placement.EnvironmentPath);
            shell.RedoCommand.Execute(Unit.Default);
            Assert.Equal("Environment_Night.xml", project.Placement.EnvironmentPath);

            // Multi-file import via ImportXmlFiles derives distinct keys
            string extCrossA = Path.Combine(externalDir, "BatchCurbA.xml");
            string extCrossB = Path.Combine(externalDir, "BatchCurbB.xml");
            string csXmlTemplate = File.ReadAllText(extCross);
            File.WriteAllText(extCrossA, csXmlTemplate);
            File.WriteAllText(extCrossB, csXmlTemplate);
            int batchImported = csListDoc.ImportXmlFiles(new string[] { extCrossA, extCrossB });
            Assert.Equal(2, batchImported);
            Assert.True(project.CrossSections.ContainsKey("BatchCurbA"));
            Assert.True(project.CrossSections.ContainsKey("BatchCurbB"));

            // Save & Reload round-trips imported assets
            shell.SaveAllCommand.Execute(Unit.Default);
            WorldProjectLoadResult reloaded = WorldProjectStorage.Load(project.WorldInfoFilePath);
            Assert.True(reloaded.Project.ModelLists.ContainsKey("Models_Custom.txt"));
            Assert.True(reloaded.Project.SoundLists.ContainsKey("Sounds_Custom.txt"));
            Assert.True(reloaded.Project.CrossSectionLists.ContainsKey("CrossSections_Custom.txt"));
            Assert.True(reloaded.Project.LaneLayouts.ContainsKey("CustomArterial"));
            Assert.True(reloaded.Project.CrossSections.ContainsKey("CurbSidewalk"));
            Assert.True(reloaded.Project.CrossSections.ContainsKey("BatchCurbA"));
            Assert.True(reloaded.Project.CrossSections.ContainsKey("BatchCurbB"));
            Assert.True(reloaded.Project.SplineTemplates.ContainsKey("RoadTemplateExt"));
            Assert.Equal("Environment_Night.xml", reloaded.Project.Placement.EnvironmentPath);
        }
        finally
        {
            DeleteTempDirectory(worldTempDir);
            DeleteTempDirectory(externalDir);
        }
    }

    [Fact]
    public void DocumentTabs_ShowDirtyAsterisk_AndClearAfterSave()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "DirtyTabTest", "Dirty Tabs", "Desc");

            ViewportDocumentViewModel viewportDoc = shell.ViewportDocument;
            WorldSettingsDocumentViewModel? settingsDoc = shell.OpenWorldSettings();
            ModelListEditorDocumentViewModel? modelsDoc = shell.OpenDefaultModelList();
            SoundListEditorDocumentViewModel? soundsDoc = shell.OpenDefaultSoundList();
            CrossSectionListEditorDocumentViewModel? csListDoc = shell.OpenDefaultCrossSectionList();
            EnvironmentEditorDocumentViewModel? envDoc = shell.OpenDefaultEnvironment();

            AssetBrowserEntry? laneEntry = shell.AssetBrowserTool.LaneLayoutItems.FirstOrDefault();
            AssetBrowserEntry? tplEntry = shell.AssetBrowserTool.SplineTemplateItems.FirstOrDefault();
            Assert.NotNull(settingsDoc);
            Assert.NotNull(modelsDoc);
            Assert.NotNull(soundsDoc);
            Assert.NotNull(csListDoc);
            Assert.NotNull(envDoc);
            Assert.NotNull(laneEntry);
            Assert.NotNull(tplEntry);

            LaneLayoutEditorDocumentViewModel? laneDoc = shell.OpenAsset(laneEntry) as LaneLayoutEditorDocumentViewModel;
            CrossSectionEditorDocumentViewModel? csDoc = shell.OpenCrossSectionEditor("Road1L");
            SplineTemplateEditorDocumentViewModel? tplDoc = shell.OpenAsset(tplEntry) as SplineTemplateEditorDocumentViewModel;
            Assert.NotNull(laneDoc);
            Assert.NotNull(csDoc);
            Assert.NotNull(tplDoc);

            Assert.DoesNotContain("*", viewportDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", settingsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", modelsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", soundsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", csListDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", envDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", laneDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", csDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", tplDoc.Title, StringComparison.Ordinal);

            settingsDoc.WorldTitle.Value = "Dirty World Title";
            modelsDoc.AddEntryCommand.Execute(Unit.Default);
            soundsDoc.AddCommand.Execute(Unit.Default);
            csListDoc.AddEntryCommand.Execute(Unit.Default);
            envDoc.ExposureKey.Value = 0.25m;
            laneDoc.AddLaneCommand.Execute(Unit.Default);
            csDoc.AddVertexCommand.Execute(Unit.Default);
            tplDoc.AddExtrusionCommand.Execute(Unit.Default);
            shell.Workspace.AddBackgroundModel("dummy_bg");

            Assert.EndsWith(" *", viewportDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", settingsDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", modelsDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", soundsDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", csListDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", envDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", laneDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", csDoc.Title, StringComparison.Ordinal);
            Assert.EndsWith(" *", tplDoc.Title, StringComparison.Ordinal);

            shell.SaveAllCommand.Execute(Unit.Default);

            Assert.DoesNotContain("*", viewportDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", settingsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", modelsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", soundsDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", csListDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", envDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", laneDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", csDoc.Title, StringComparison.Ordinal);
            Assert.DoesNotContain("*", tplDoc.Title, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void CrossSectionListEditor_CrudDuplicateMoveOpenAndUndoRedo_SyncProjectAndTsv()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "CsListWorld", "CsListWorld", "");

            AssetBrowserEntry csListAsset = Assert.Single(shell.AssetBrowserTool.CrossSectionListItems);
            CrossSectionListEditorDocumentViewModel csListVm = Assert.IsType<CrossSectionListEditorDocumentViewModel>(
                shell.OpenAsset(csListAsset));
            Assert.Single(csListVm.Entries);
            Assert.Equal("Road1L\tCrossSections/Road1L.xml", csListVm.LiveTsvPreview.Value);

            // Add new CrossSection entry + verify default CrossSectionDocument creation & Undo/Redo
            csListVm.AddEntryCommand.Execute(Unit.Default);
            Assert.Equal(2, csListVm.Entries.Count);
            string addedKey = csListVm.SelectedRow.Value!.Key;
            Assert.True(project.CrossSections.ContainsKey(addedKey));
            Assert.Equal($"{addedKey}\tCrossSections/{addedKey}.xml", csListVm.LiveTsvPreview.Value);

            // Open 2D CrossSectionEditor directly from list
            csListVm.OpenCrossSectionEditorCommand.Execute(Unit.Default);
            CrossSectionEditorDocumentViewModel openedCsVm = Assert.IsType<CrossSectionEditorDocumentViewModel>(
                shell.DockFactory.DocumentDock!.ActiveDockable);
            Assert.Equal(addedKey, openedCsVm.CrossSectionKey);

            // Rename key & check re-keying in project.CrossSections + LiveTsvPreview
            csListVm.EntryKey.Value = "CustomCurb";
            Assert.True(project.CrossSections.ContainsKey("CustomCurb"));
            Assert.False(project.CrossSections.ContainsKey(addedKey));
            Assert.Equal($"CustomCurb\tCrossSections/{addedKey}.xml", csListVm.LiveTsvPreview.Value);

            // Duplicate entry
            csListVm.DuplicateEntryCommand.Execute(Unit.Default);
            Assert.Equal(3, csListVm.Entries.Count);
            Assert.Equal("CustomCurb_Copy", csListVm.Entries[2].Key);
            Assert.True(project.CrossSections.ContainsKey("CustomCurb_Copy"));

            // MoveUp + Undo
            csListVm.SelectedRow.Value = csListVm.Entries[2];
            csListVm.MoveUpCommand.Execute(Unit.Default);
            Assert.Equal("CustomCurb_Copy", project.CrossSectionLists["CrossSections.txt"].Entries[1].Key);
            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal("CustomCurb_Copy", project.CrossSectionLists["CrossSections.txt"].Entries[2].Key);

            // Create an extra list via Tab 4 & delete with Undo
            shell.AssetBrowserTool.SelectedTabIndex.Value = 4;
            shell.AssetBrowserTool.NewResourceKey.Value = "CrossSections_Extra";
            shell.AssetBrowserTool.CreateActiveResourceCommand.Execute(Unit.Default);
            Assert.Equal(2, project.CrossSectionLists.Count);
            Assert.Equal(2, shell.AssetBrowserTool.CrossSectionListItems.Count);

            AssetBrowserEntry extraEntry = Assert.Single(
                shell.AssetBrowserTool.CrossSectionListItems,
                i => i.RelativePath == "CrossSections_Extra.txt");
            shell.AssetBrowserTool.SelectedItem.Value = extraEntry;
            Assert.True(shell.AssetBrowserTool.CanDeleteSelected.Value);
            shell.AssetBrowserTool.DeleteSelectedCommand.Execute(Unit.Default);
            Assert.Single(project.CrossSectionLists);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(2, project.CrossSectionLists.Count);

            // Save & Reload
            shell.SaveAllCommand.Execute(Unit.Default);
            WorldProjectLoadResult reloaded = WorldProjectStorage.Load(project.WorldInfoFilePath);
            Assert.DoesNotContain(reloaded.Diagnostics, static d => d.Severity == Serialization.Diagnostics.DiagnosticSeverity.Error);
            Assert.True(reloaded.Project.CrossSections.ContainsKey("CustomCurb"));
            Assert.True(reloaded.Project.CrossSections.ContainsKey("CustomCurb_Copy"));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void AvaloniaUi_CrossSectionListEditorView_PreservesFocusAndMeasuresCleanly()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string tempDir = CreateTempDirectory();
        try
        {
            AvaloniaUiTestHost.Run(() =>
            {
                using MainWindowViewModel shell = new();
                WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "CsUiWorld", "CsUi", "");

                CrossSectionListEditorDocumentViewModel? csListVm = shell.OpenDefaultCrossSectionList();
                Assert.NotNull(csListVm);
                CrossSectionListRowViewModel? initialRow = csListVm!.SelectedRow.Value;
                Assert.NotNull(initialRow);

                CrossSectionListEditorView view = new()
                {
                    DataContext = csListVm,
                };

                Window host = new()
                {
                    Width = 960,
                    Height = 640,
                    ShowInTaskbar = false,
                    Opacity = 0,
                    Position = new PixelPoint(-20000, -20000),
                    Content = view,
                };

                host.Show();
                Dispatcher.UIThread.RunJobs();

                view.Measure(new Size(960, 640));
                view.Arrange(new Rect(0, 0, 960, 640));
                Dispatcher.UIThread.RunJobs();

                TextBox? entryKeyBox = view.GetVisualDescendants()
                    .OfType<TextBox>()
                    .FirstOrDefault(tb => tb.Text == csListVm.EntryKey.Value);
                Assert.NotNull(entryKeyBox);

                entryKeyBox!.Focus();
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused);

                entryKeyBox.Text = "A";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused);

                entryKeyBox.Text = "A ";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused);
                Assert.Equal("A ", entryKeyBox.Text);

                entryKeyBox.Text = "A Road";
                Dispatcher.UIThread.RunJobs();
                Assert.True(entryKeyBox.IsFocused);
                Assert.Same(initialRow, csListVm.SelectedRow.Value);
                Assert.Equal("A Road", project.CrossSectionLists["CrossSections.txt"].Entries[0].Key);
                Assert.Equal("A Road\tCrossSections/Road1L.xml", csListVm.LiveTsvPreview.Value);

                host.Close();
            });
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void EnvironmentEditor_DirectNumericInputs_SyncWithSlidersAndSupportUndoRedo()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "EnvNumericTest", "Env Numeric", "");
            string envKey = project.Environments.Keys.First();
            using EnvironmentEditorDocumentViewModel envVm = new(shell.Workspace, envKey);

            envVm.IblIntensityNumeric.Value = 2.75m;
            envVm.BloomSoftKneeNumeric.Value = 0.825m;

            Assert.Equal(2.75, envVm.IblIntensity.Value, 3);
            Assert.Equal(2.75f, project.Environments[envKey].Ibl.Intensity, 3);
            Assert.Equal(0.825, envVm.BloomSoftKnee.Value, 3);
            Assert.Equal(0.825f, project.Environments[envKey].Bloom.SoftKnee, 3);

            envVm.BloomIntensity.Value = 1.45;
            Assert.Equal(1.45m, envVm.BloomIntensityNumeric.Value);
            Assert.Equal(1.45f, project.Environments[envKey].Bloom.Intensity, 3);

            shell.UndoCommand.Execute(Unit.Default);
            Assert.Equal(0.2f, project.Environments[envKey].Bloom.Intensity, 3);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void WorldSettings_EditsCameraDirectionalLightAndAvatar_WithUndoRedoAndRoundTrip()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "SceneSettingsTest", "Scene Settings", "");
            using WorldSettingsDocumentViewModel settingsVm = new(shell.Workspace);

            settingsVm.CameraChunkX.Value = 1m;
            settingsVm.CameraChunkZ.Value = -2m;
            settingsVm.CameraPosX.Value = 15.5m;
            settingsVm.CameraPosY.Value = 8.25m;
            settingsVm.CameraPosZ.Value = 42.0m;
            settingsVm.CameraRotY.Value = 90m;

            Assert.Equal(1, project.Placement.Camera.Pose.Chunk.X);
            Assert.Equal(-2, project.Placement.Camera.Pose.Chunk.Z);
            Assert.Equal(15.5, project.Placement.Camera.Pose.LocalPose.X, 4);
            Assert.Equal(90.0, project.Placement.Camera.Pose.LocalPose.RotationY, 4);

            settingsVm.LightColorHex.Value = "#FFEECC";
            settingsVm.LightDirectionX.Value = 0.5m;
            settingsVm.LightDirectionY.Value = -3.0m;
            settingsVm.LightDirectionZ.Value = 1.25m;
            settingsVm.LightIntensity.Value = 85000m;

            Assert.Equal("#FFEECC", project.Placement.DirectionalLight.ColorHex);
            Assert.Equal(0.5, project.Placement.DirectionalLight.DirectionX, 4);
            Assert.Equal(85000.0, project.Placement.DirectionalLight.Intensity, 4);

            settingsVm.AvatarXmlPath.Value = "Avatars/Bus.xml";
            settingsVm.AvatarHasInitialPose.Value = true;
            settingsVm.AvatarChunkX.Value = 2m;
            settingsVm.AvatarPosX.Value = 10m;
            settingsVm.AvatarPosY.Value = 1.5m;
            settingsVm.AvatarPosZ.Value = 20m;

            Assert.NotNull(project.Placement.Avatar);
            Assert.Equal("Avatars/Bus.xml", project.Placement.Avatar!.XmlPath);
            Assert.True(project.Placement.Avatar.InitialPose.HasValue);
            Assert.Equal(2, project.Placement.Avatar.InitialPose!.Value.Chunk.X);
            Assert.Equal(10.0, project.Placement.Avatar.InitialPose.Value.LocalPose.X, 4);

            shell.SaveAllCommand.Execute(Unit.Default);
            WorldProjectLoadResult reloaded = WorldProjectStorage.Load(project.WorldInfoFilePath!);
            Assert.DoesNotContain(reloaded.Diagnostics, d => d.Severity == Serialization.Diagnostics.DiagnosticSeverity.Error);
            Assert.Equal(1, reloaded.Project.Placement.Camera.Pose.Chunk.X);
            Assert.Equal(15.5, reloaded.Project.Placement.Camera.Pose.LocalPose.X, 4);
            Assert.Equal("#FFEECC", reloaded.Project.Placement.DirectionalLight.ColorHex);
            Assert.Equal(85000.0, reloaded.Project.Placement.DirectionalLight.Intensity, 4);
            Assert.NotNull(reloaded.Project.Placement.Avatar);
            Assert.Equal("Avatars/Bus.xml", reloaded.Project.Placement.Avatar!.XmlPath);
            Assert.True(reloaded.Project.Placement.Avatar.InitialPose.HasValue);
            Assert.Equal(2, reloaded.Project.Placement.Avatar.InitialPose!.Value.Chunk.X);

            settingsVm.ClearAvatarCommand.Execute(Unit.Default);
            Assert.Null(project.Placement.Avatar);
            shell.UndoCommand.Execute(Unit.Default);
            Assert.NotNull(project.Placement.Avatar);
            Assert.Equal("Avatars/Bus.xml", project.Placement.Avatar!.XmlPath);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void LaneLayoutEditor_IncrementsCanvasVersionOnInPlaceLaneEditsAndDrag()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "CanvasRedraw", "Canvas Redraw", "");
            using LaneLayoutEditorDocumentViewModel vm = new(shell.Workspace, "Layout1");

            int v0 = vm.CanvasVersion.Value;
            vm.SelectLaneIndex(0);
            vm.LaneX.Value = -5.25m;
            int v1 = vm.CanvasVersion.Value;
            Assert.True(v0 < v1);
            Assert.Equal(-5.25f, project.LaneLayouts["Layout1"].Lanes[0].X, 3);

            vm.LeftWidth.Value = 2.75m;
            int v2 = vm.CanvasVersion.Value;
            Assert.True(v1 < v2);
            Assert.Equal(2.75f, project.LaneLayouts["Layout1"].Lanes[0].LeftWidth, 3);

            vm.MoveLaneFromCanvas(0, -4.5f, 0.25f);
            int v3 = vm.CanvasVersion.Value;
            Assert.True(v2 < v3);
            Assert.Equal(-4.5f, project.LaneLayouts["Layout1"].Lanes[0].X, 3);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void Workspace_RenamesLaneLayoutTemplatesCrossSectionAndAssetFiles_UpdatingReferencesOpenTabsAndUndoRedo()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "RenameTest", "Rename Test", "");
            WorldWorkspaceService ws = shell.Workspace;

            Assert.True(ws.CreateNewJunctionTemplate("J1", out _, out _));
            project.Placement.Junctions.Add(new JunctionPlacementNode
            {
                Id = "j_001",
                Key = "j_001",
                TemplateKey = "J1",
                Origin = JunctionOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.Identity),
            });

            // Open editors before renaming to verify live tab replacement
            shell.OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.LaneLayout, "Layout1", "LaneLayouts/Layout1.xml", false));
            shell.OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.SplineTemplate, "Spline1", "Templates/Splines/Spline1.csx", false));
            shell.OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.JunctionTemplate, "J1", "Templates/Junctions/J1.csx", false));
            shell.OpenCrossSectionEditor("Road1L");

            // 1. Rename LaneLayout
            Assert.True(ws.RenameLaneLayout("Layout1", "MainRoadLayout"));
            Assert.False(project.LaneLayouts.ContainsKey("Layout1"));
            Assert.True(project.LaneLayouts.ContainsKey("MainRoadLayout"));
            Assert.Contains(project.Init.LaneLayouts, l => l.Key == "MainRoadLayout");
            Assert.Equal("MainRoadLayout", project.SplineTemplates["Spline1"].OutletLayoutKey);
            Assert.Equal("MainRoadLayout", project.JunctionTemplates["J1"].Ports[0].LayoutKey);
            Assert.Contains(shell.DockFactory.DocumentDock!.VisibleDockables!.OfType<LaneLayoutEditorDocumentViewModel>(), d => d.LayoutKey == "MainRoadLayout");
            Assert.DoesNotContain(shell.DockFactory.DocumentDock!.VisibleDockables!.OfType<LaneLayoutEditorDocumentViewModel>(), d => d.LayoutKey == "Layout1");

            Assert.True(ws.Undo());
            Assert.True(project.LaneLayouts.ContainsKey("Layout1"));
            Assert.Equal("Layout1", project.SplineTemplates["Spline1"].OutletLayoutKey);
            Assert.True(ws.Redo());
            Assert.True(project.LaneLayouts.ContainsKey("MainRoadLayout"));

            // 2. Rename SplineTemplate
            Assert.True(ws.RenameSplineTemplate("Spline1", "ArterialSpline"));
            Assert.False(project.SplineTemplates.ContainsKey("Spline1"));
            Assert.True(project.SplineTemplates.ContainsKey("ArterialSpline"));
            Assert.Equal("ArterialSpline", project.Placement.Splines[0].TemplateKey);
            Assert.Contains(shell.DockFactory.DocumentDock!.VisibleDockables!.OfType<SplineTemplateEditorDocumentViewModel>(), d => d.TemplateKey == "ArterialSpline");

            Assert.True(ws.Undo());
            Assert.True(project.SplineTemplates.ContainsKey("Spline1"));
            Assert.Equal("Spline1", project.Placement.Splines[0].TemplateKey);
            Assert.True(ws.Redo());
            Assert.True(project.SplineTemplates.ContainsKey("ArterialSpline"));

            // 3. Rename JunctionTemplate
            Assert.True(ws.RenameJunctionTemplate("J1", "MainCross"));
            Assert.False(project.JunctionTemplates.ContainsKey("J1"));
            Assert.True(project.JunctionTemplates.ContainsKey("MainCross"));
            Assert.Equal("MainCross", project.Placement.Junctions[0].TemplateKey);
            Assert.Contains(shell.DockFactory.DocumentDock!.VisibleDockables!.OfType<JunctionTemplateEditorDocumentViewModel>(), d => d.TemplateKey == "MainCross");

            Assert.True(ws.Undo());
            Assert.True(project.JunctionTemplates.ContainsKey("J1"));
            Assert.Equal("J1", project.Placement.Junctions[0].TemplateKey);
            Assert.True(ws.Redo());
            Assert.True(project.JunctionTemplates.ContainsKey("MainCross"));

            // 4. Rename CrossSection
            Assert.True(ws.RenameCrossSection("Road1L", "AsphaltRoad"));
            Assert.False(project.CrossSections.ContainsKey("Road1L"));
            Assert.True(project.CrossSections.ContainsKey("AsphaltRoad"));
            Assert.Contains(project.CrossSectionLists["CrossSections.txt"].Entries, e => e.Key == "AsphaltRoad");
            Assert.Equal("AsphaltRoad", project.SplineTemplates["ArterialSpline"].Extrusions[0].CrossSectionKey);
            Assert.Contains(shell.DockFactory.DocumentDock!.VisibleDockables!.OfType<CrossSectionEditorDocumentViewModel>(), d => d.CrossSectionKey == "AsphaltRoad");

            Assert.True(ws.Undo());
            Assert.True(project.CrossSections.ContainsKey("Road1L"));
            Assert.Equal("Road1L", project.SplineTemplates["ArterialSpline"].Extrusions[0].CrossSectionKey);
            Assert.True(ws.Redo());
            Assert.True(project.CrossSections.ContainsKey("AsphaltRoad"));

            // 5. Rename Environment & ModelList asset files
            Assert.True(ws.RenameAssetFile(AssetRenameKind.Environment, "Environment1.xml", "Daylight.xml"));
            Assert.False(project.Environments.ContainsKey("Environment1.xml"));
            Assert.True(project.Environments.ContainsKey("Daylight.xml"));
            Assert.Equal("Daylight.xml", project.Placement.EnvironmentPath);

            Assert.True(ws.Undo());
            Assert.True(project.Environments.ContainsKey("Environment1.xml"));
            Assert.Equal("Environment1.xml", project.Placement.EnvironmentPath);
            Assert.True(ws.Redo());
            Assert.True(project.Environments.ContainsKey("Daylight.xml"));

            Assert.True(ws.RenameAssetFile(AssetRenameKind.ModelList, "Models.txt", "PropsList.txt"));
            Assert.False(project.ModelLists.ContainsKey("Models.txt"));
            Assert.True(project.ModelLists.ContainsKey("PropsList.txt"));
            Assert.Contains(project.Init.ModelLists, m => m.RelativePath == "PropsList.txt");

            Assert.True(ws.Undo());
            Assert.True(project.ModelLists.ContainsKey("Models.txt"));
            Assert.True(ws.Redo());
            Assert.True(project.ModelLists.ContainsKey("PropsList.txt"));
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void SplineTemplateEditor_SwitchOutletLayoutFromMissingKey_UpdatesCleanlyAndIgnoresNull()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "SplineComboTest", "Spline Combo Test", "");
            WorldWorkspaceService ws = shell.Workspace;

            ws.MutateSplineTemplate("Spline1", "セット未定義レイアウト", draft =>
            {
                draft.OutletLayoutKey = "MissingLayout";
                draft.Extrusions.Add(new SplineTemplateExtrusionRule
                {
                    CrossSectionKey = "MissingCs",
                    From = 0.0,
                });
            });

            using SplineTemplateEditorDocumentViewModel vm = new(ws, "Spline1");
            Assert.True(vm.HasWarningBanner.Value);
            Assert.Contains("MissingLayout", vm.AvailableLaneLayoutKeys);
            Assert.Contains("MissingCs", vm.AvailableCrossSectionKeys);
            Assert.Equal("MissingLayout", vm.OutletLayoutKey.Value);

            // Simulate transient null pushed by Avalonia ComboBox when selection resets
            vm.OutletLayoutKey.Value = null!;
            Assert.Equal("MissingLayout", project.SplineTemplates["Spline1"].OutletLayoutKey);

            // Switch from missing layout key to valid existing layout key
            vm.OutletLayoutKey.Value = "Layout1";
            Assert.Equal("Layout1", project.SplineTemplates["Spline1"].OutletLayoutKey);
            Assert.DoesNotContain("MissingLayout", vm.AvailableLaneLayoutKeys);
            Assert.False(vm.HasWarningBanner.Value);

            // Same resilience check for extrusion CrossSectionKey
            SplineTemplateExtrusionRow? missingExtRow = vm.Extrusions.FirstOrDefault(r => r.Model.CrossSectionKey == "MissingCs");
            Assert.NotNull(missingExtRow);
            vm.SelectedExtrusion.Value = missingExtRow;
            vm.ExtCrossSectionKey.Value = null!;
            Assert.Equal("MissingCs", project.SplineTemplates["Spline1"].Extrusions[missingExtRow!.Index].CrossSectionKey);

            vm.ExtCrossSectionKey.Value = "Road1L";
            Assert.Equal("Road1L", project.SplineTemplates["Spline1"].Extrusions[missingExtRow.Index].CrossSectionKey);
            Assert.DoesNotContain("MissingCs", vm.AvailableCrossSectionKeys);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void LaneLayoutAndInspectorAndJunction_ComboBoxMissingKeyAndNull_DoNotThrow()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "AllComboTest", "All Combo Test", "");
            WorldWorkspaceService ws = shell.Workspace;

            // 1. LaneLayoutEditorDocumentViewModel
            LaneLayoutDocument layoutDoc = project.LaneLayouts["Layout1"];
            LaneDefinition originalLane = layoutDoc.Lanes[0];
            layoutDoc.Lanes[0] = originalLane with { AllowedTrafficKey = "MissingTraffic" };
            using LaneLayoutEditorDocumentViewModel laneVm = new(ws, "Layout1");
            Assert.Contains("MissingTraffic", laneVm.AvailableTrafficKeys);
            laneVm.AllowedTrafficKey.Value = null!;
            Assert.Equal("MissingTraffic", project.LaneLayouts["Layout1"].Lanes[0].AllowedTrafficKey);
            string validTrafficKey = laneVm.AvailableTrafficKeys.First(k => k != "MissingTraffic");
            laneVm.AllowedTrafficKey.Value = validTrafficKey;
            Assert.Equal(validTrafficKey, project.LaneLayouts["Layout1"].Lanes[0].AllowedTrafficKey);
            Assert.DoesNotContain("MissingTraffic", laneVm.AvailableTrafficKeys);

            // 2. InspectorToolViewModel (Spline, Junction, Prop, Background)
            Assert.True(ws.CreateNewJunctionTemplate("J1", out _, out _));
            ChunkPropPlacement prop = new("p_1", "MissingModel", ChunkIndexModel.Zero, PoseDegreesModel.Identity);
            project.Placement.Props.Add(prop);
            project.Placement.BackgroundModels.Add("MissingBgModel");
            SplinePlacementNode spline = project.Placement.Splines[0];
            spline.TemplateKey = "MissingSplineTpl";
            JunctionPlacementNode junction = new()
            {
                Id = "j_1",
                Key = "j_1",
                TemplateKey = "MissingJunctionTpl",
                Origin = JunctionOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.Identity),
            };
            project.Placement.Junctions.Add(junction);
            ws.ProjectRevision.Value++;

            using InspectorToolViewModel inspector = new(ws);

            ws.SelectedSplineId.Value = spline.Id;
            inspector.SplineTemplateKey.Value = null!;
            Assert.Equal("MissingSplineTpl", ws.FindSpline(spline.Id)!.TemplateKey);
            inspector.SplineTemplateKey.Value = "Spline1";
            Assert.Equal("Spline1", ws.FindSpline(spline.Id)!.TemplateKey);

            ws.SelectedJunctionId.Value = junction.Id;
            inspector.JunctionTemplateKey.Value = null!;
            Assert.Equal("MissingJunctionTpl", ws.FindJunction(junction.Id)!.TemplateKey);
            inspector.JunctionTemplateKey.Value = "J1";
            Assert.Equal("J1", ws.FindJunction(junction.Id)!.TemplateKey);

            ws.SelectedPropId.Value = prop.Id;
            inspector.SelectedPropModelKey.Value = null!;
            Assert.Equal("MissingModel", ws.FindProp(prop.Id)!.ModelKey);

            ws.SelectedBackgroundModelIndex.Value = 0;
            inspector.SelectedBackgroundModelKey.Value = null!;
            Assert.Equal("MissingBgModel", project.Placement.BackgroundModels[0]);

            // 3. JunctionTemplateEditorDocumentViewModel transient null checks
            using JunctionTemplateEditorDocumentViewModel jtVm = new(ws, "J1");
            jtVm.PortLayoutKey.Value = null!;
            jtVm.PathFromPortKey.Value = null!;
            jtVm.PathToPortKey.Value = null!;
            jtVm.PathAllowedTrafficGroupKey.Value = null!;
            jtVm.RelayLayoutKey.Value = null!;
            jtVm.StaticPropModelKey.Value = null!;

            // 4. PropModelKeysEditorViewModel switching slot from missing model key
            List<string> committed = new();
            System.Collections.ObjectModel.ObservableCollection<string> models = ["ModelA", "ModelB"];
            using TransportX.WorldEditor.ViewModels.Controls.PropModelKeysEditorViewModel propModelsVm = new(models, keys =>
            {
                committed.Clear();
                committed.AddRange(keys);
            });
            propModelsVm.SetKeys(["MissingModel"]);
            Assert.Single(propModelsVm.Slots);
            TransportX.WorldEditor.ViewModels.Controls.PropModelKeyChoice validChoice = propModelsVm.Slots[0].Options.First(o => o.ModelKey == "ModelA");
            propModelsVm.Slots[0].SelectedChoice.Value = null;
            Assert.Equal(["MissingModel"], propModelsVm.ModelKeys);
            propModelsVm.Slots[0].SelectedChoice.Value = validChoice;
            Assert.Equal(["ModelA"], propModelsVm.ModelKeys);
            Assert.Equal(["ModelA"], committed);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void SplineTimeline_PropCountAndMaxLength_SyncMutuallyWithCountAsMaster()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "PropMaxLenTest", "Prop MaxLength Test", "");
            WorldWorkspaceService ws = shell.Workspace;
            SplinePlacementNode spline = project.Placement.Splines[0];

            using TimelineToolViewModel timeline = new(ws);
            ws.SelectedSplineId.Value = spline.Id;
            timeline.AddPropCommand.Execute(Unit.Default);

            Assert.True(timeline.IsPropSelected.Value);
            Assert.Null(timeline.PropCount.Value);
            Assert.Null(timeline.PropMaxLength.Value);

            timeline.PropInterval.Value = 15m;
            Assert.Null(timeline.PropCount.Value);
            Assert.Null(timeline.PropMaxLength.Value);

            // Setting Count updates MaxLength (= Interval * Count)
            timeline.PropCount.Value = 4m;
            Assert.Equal(60m, timeline.PropMaxLength.Value);
            Assert.Equal(4, ws.FindSpline(spline.Id)!.Props[0].Count);

            // Setting MaxLength computes Count = floor(MaxLength / Interval) and snaps MaxLength to Interval * Count
            timeline.PropMaxLength.Value = 50m;
            Assert.Equal(3m, timeline.PropCount.Value);
            Assert.Equal(45m, timeline.PropMaxLength.Value);
            Assert.Equal(3, ws.FindSpline(spline.Id)!.Props[0].Count);

            // Changing Interval uses Count (master) to recompute MaxLength
            timeline.PropInterval.Value = 20m;
            Assert.Equal(3m, timeline.PropCount.Value);
            Assert.Equal(60m, timeline.PropMaxLength.Value);
            Assert.Equal(3, ws.FindSpline(spline.Id)!.Props[0].Count);
            Assert.Equal(20.0, ws.FindSpline(spline.Id)!.Props[0].Interval, 4);

            // MaxLength smaller than Interval clamps Count to 1 and snaps MaxLength to Interval * 1
            timeline.PropMaxLength.Value = 5m;
            Assert.Equal(1m, timeline.PropCount.Value);
            Assert.Equal(20m, timeline.PropMaxLength.Value);

            // Clearing MaxLength clears Count (unlimited)
            timeline.PropMaxLength.Value = null;
            Assert.Null(timeline.PropCount.Value);
            Assert.Equal(int.MaxValue, ws.FindSpline(spline.Id)!.Props[0].Count);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void ViewportPicking_TryProjectRayToSpline_ReturnsAccurateSAndLanePoints()
    {
        TransportX.Network.LaneTrafficType carType = new("Car");
        TransportX.Network.LaneTrafficGroup group = new(carType);
        TransportX.Network.LaneWidth width = new(1.75f, 1.75f);
        TransportX.Network.Lane leftLane = new(group, TransportX.Network.FlowDirections.InOut, new System.Numerics.Vector2(-2.0f, 0f), width);
        TransportX.Network.Lane rightLane = new(group, TransportX.Network.FlowDirections.InOut, new System.Numerics.Vector2(2.0f, 0f), width);
        TransportX.Network.LaneLayout layout = new([leftLane, rightLane]);

        TransportX.Extensions.Network.Elements.SplineSegment segment = new()
        {
            FromS = 0f,
            ToS = 100f,
            Length = 100f,
            Pose = TransportX.Pose.Identity,
            Curvature = 0f,
            Gradient = 0f,
            GradientDelta = 0f,
            Cant = 0f,
            CantDelta = 0f,
        };
        TransportX.Extensions.Network.Elements.Spline runtimeSpline = new(
            TransportX.Spatial.WorldPose.Zero,
            layout,
            [segment]);

        SplinePlacementNode node = new()
        {
            Id = "sp_probe",
            Key = "sp_probe",
            TemplateKey = "Spline1",
            Origin = SplineOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.Identity),
        };
        TransportX.WorldEditor.Rendering.Worlds.SplineRenderEntry entry = new(
            node,
            [runtimeSpline],
            100f,
            new Dictionary<string, double>(),
            [],
            [],
            TransportX.Spatial.ChunkIndex.Zero,
            []);

        TransportX.WorldEditor.Rendering.Interaction.ViewportRay ray = new(
            TransportX.Spatial.ChunkIndex.Zero,
            new System.Numerics.Vector3(0.5f, 50f, 37.5f),
            new System.Numerics.Vector3(0f, -1f, 0f));

        TransportX.WorldEditor.Rendering.Worlds.SplineCursorProbeResult? probe =
            TransportX.WorldEditor.Rendering.Interaction.ViewportPickingAndGizmoService.TryProjectRayToSpline(ray, entry);
        Assert.NotNull(probe);
        Assert.Equal("sp_probe", probe!.Value.SplineId);
        Assert.Equal(37.5f, probe.Value.S, 2);
        Assert.Equal(100f, probe.Value.TotalLength, 2);
        Assert.Equal(37.5f, probe.Value.CenterWorldPose.Pose.Position.Z, 2);
        Assert.Equal(2, probe.Value.LanePathWorldPoses.Count);

        float[] sortedLaneX = probe.Value.LanePathWorldPoses.Select(wp => wp.Pose.Position.X).OrderBy(x => x).ToArray();
        Assert.Equal(-2.0f, sortedLaneX[0], 2);
        Assert.Equal(2.0f, sortedLaneX[1], 2);
        foreach (TransportX.Spatial.WorldPose laneWp in probe.Value.LanePathWorldPoses)
        {
            Assert.Equal(37.5f, laneWp.Pose.Position.Z, 2);
        }
    }

    [Fact]
    public void SplineTimeline_PropBlockLength_ReflectsCountAndInterval()
    {
        Assert.Equal(20.0, TimelineToolViewModel.ComputePropBlockEndS(0.0, 100.0, 20.0, 1), 4);
        Assert.Equal(60.0, TimelineToolViewModel.ComputePropBlockEndS(0.0, 100.0, 20.0, 3), 4);
        Assert.Equal(100.0, TimelineToolViewModel.ComputePropBlockEndS(0.0, 100.0, 20.0, 10), 4);
        Assert.Equal(100.0, TimelineToolViewModel.ComputePropBlockEndS(0.0, 100.0, 20.0, int.MaxValue), 4);
        Assert.Equal(45.0, TimelineToolViewModel.ComputePropBlockEndS(15.0, 100.0, 10.0, 3), 4);

        string tempDir = CreateTempDirectory();
        try
        {
            using MainWindowViewModel shell = new();
            WorldProject project = shell.CreateAndActivateWorld(tempDir, "Author", "PropLenTest", "Prop Len Test", "");
            WorldWorkspaceService ws = shell.Workspace;
            SplinePlacementNode spline = project.Placement.Splines[0];

            using TimelineToolViewModel timeline = new(ws);
            ws.SelectedSplineId.Value = spline.Id;
            timeline.AddPropCommand.Execute(Unit.Default);

            timeline.PropInterval.Value = 10m;
            timeline.PropCount.Value = 3m;
            SplineTimelineBlockItem? propBlock = timeline.TimelineBlocks.FirstOrDefault(b => b.Track == SplineTimelineTrackKind.Props);
            Assert.NotNull(propBlock);
            Assert.Equal(0.0, propBlock!.StartS, 3);
            Assert.Equal(30.0, propBlock.EndS, 3);
        }
        finally
        {
            DeleteTempDirectory(tempDir);
        }
    }

    [Fact]
    public void SplineTimelineCanvas_OverlappingPropsAndExtrusions_PackIntoSeparateSubLanes()
    {
        List<SplineTimelineBlockItem> blocks =
        [
            new(SplineTimelineTrackKind.Props, 0, 0.0, 50.0, "P1", null),
            new(SplineTimelineTrackKind.Props, 1, 10.0, 60.0, "P2", null),
            new(SplineTimelineTrackKind.Props, 2, 70.0, 90.0, "P3", null),
            new(SplineTimelineTrackKind.Extrusions, 0, 0.0, 100.0, "E1", null),
            new(SplineTimelineTrackKind.Extrusions, 1, 0.0, 100.0, "E2", null),
        ];

        SplineTimelineCanvas.TimelineCanvasLayout layout = SplineTimelineCanvas.ComputeLayout(blocks, 4.0);

        SplineTimelineCanvas.TimelineTrackLayout propsTrack = layout.Tracks.First(t => t.TrackRow == 3);
        SplineTimelineCanvas.TimelineTrackLayout extTrack = layout.Tracks.First(t => t.TrackRow == 5);
        Assert.Equal(2, propsTrack.SubLaneCount);
        Assert.Equal(2, extTrack.SubLaneCount);

        SplineTimelineCanvas.TimelinePlacedBlock p1 = layout.PlacedBlocks.First(b => b.Block.Track == SplineTimelineTrackKind.Props && b.Block.Index == 0);
        SplineTimelineCanvas.TimelinePlacedBlock p2 = layout.PlacedBlocks.First(b => b.Block.Track == SplineTimelineTrackKind.Props && b.Block.Index == 1);
        SplineTimelineCanvas.TimelinePlacedBlock p3 = layout.PlacedBlocks.First(b => b.Block.Track == SplineTimelineTrackKind.Props && b.Block.Index == 2);
        Assert.Equal(0, p1.SubLane);
        Assert.Equal(1, p2.SubLane);
        Assert.Equal(0, p3.SubLane);
        Assert.False(p1.Bounds.Intersects(p2.Bounds));

        SplineTimelineCanvas.TimelinePlacedBlock e1 = layout.PlacedBlocks.First(b => b.Block.Track == SplineTimelineTrackKind.Extrusions && b.Block.Index == 0);
        SplineTimelineCanvas.TimelinePlacedBlock e2 = layout.PlacedBlocks.First(b => b.Block.Track == SplineTimelineTrackKind.Extrusions && b.Block.Index == 1);
        Assert.NotEqual(e1.SubLane, e2.SubLane);
        Assert.False(e1.Bounds.Intersects(e2.Bounds));
    }

    [Fact]
    public void EditorSplineNetworkBuilder_ClampPreviewPropCount_CapsExcessiveInstancesWithWarning()
    {
        TransportX.WorldEditor.Rendering.Diagnostics.EditorErrorCollector collector = new();
        int clamped = TransportX.WorldEditor.Rendering.Worlds.EditorSplineNetworkBuilder.ClampPreviewPropCount(
            0.0,
            200.0,
            0.1,
            int.MaxValue,
            "sp_1",
            "P1",
            collector);

        Assert.Equal(TransportX.WorldEditor.Rendering.Worlds.EditorSplineNetworkBuilder.MaxPreviewPropInstancesPerRule, clamped);
        Assert.Single(collector.Errors);
        Assert.Equal(TransportX.Diagnostics.ErrorLevel.Warning, collector.Errors[0].Level);

        TransportX.WorldEditor.Rendering.Diagnostics.EditorErrorCollector cleanCollector = new();
        int unclamped = TransportX.WorldEditor.Rendering.Worlds.EditorSplineNetworkBuilder.ClampPreviewPropCount(
            0.0,
            200.0,
            20.0,
            int.MaxValue,
            "sp_1",
            "P2",
            cleanCollector);

        Assert.Equal(int.MaxValue, unclamped);
        Assert.Empty(cleanCollector.Errors);
    }

    private static string? FindRepoRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "external", "TransportX")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }
}
