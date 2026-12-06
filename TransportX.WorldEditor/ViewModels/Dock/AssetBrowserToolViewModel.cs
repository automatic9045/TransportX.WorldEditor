using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dock.Model.Mvvm.Controls;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Services;

namespace TransportX.WorldEditor.ViewModels.Dock;

/// <summary>
/// Categorized world asset item displayed in <see cref="AssetBrowserToolViewModel"/>.
/// </summary>
public enum AssetBrowserItemKind
{
    WorldSettings,
    ModelList,
    SoundList,
    CrossSectionList,
    Environment,
    LaneLayout,
    SplineTemplate,
    JunctionTemplate,
}

public sealed record AssetBrowserEntry(
    AssetBrowserItemKind Kind,
    string Key,
    string RelativePath,
    bool IsProtected)
{
    public string DisplayKey => IsProtected ? $"[保護] {Key}" : Key;
    public string DisplayLabel => IsProtected ? $"[保護] {Key} ({RelativePath})" : $"{Key} ({RelativePath})";
}

/// <summary>
/// Tool ViewModel listing editable resources, layouts, cross-sections, and templates
/// with commands to open tabs or create new LaneLayouts / CrossSections.
/// </summary>
public sealed class AssetBrowserToolViewModel : Tool, IDisposable
{
    private readonly WorldWorkspaceService Workspace;
    private readonly Action<AssetBrowserEntry> OpenCallback;
    private readonly Action<AssetBrowserEntry>? DeletedCallback;
    private readonly IFileDialogService DialogService;
    private readonly CompositeDisposable Disposables = new();
    public ObservableCollection<AssetBrowserEntry> Items { get; } = new();
    public ObservableCollection<AssetBrowserEntry> ActiveTabItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> BasicItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> ModelListItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> SoundListItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> CrossSectionListItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> LaneLayoutItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> SplineTemplateItems { get; } = new();
    public ObservableCollection<AssetBrowserEntry> JunctionTemplateItems { get; } = new();
    public BindableReactiveProperty<AssetBrowserEntry?> SelectedItem { get; }
    public BindableReactiveProperty<string> NewResourceKey { get; }
    public BindableReactiveProperty<int> SelectedTabIndex { get; }
    public BindableReactiveProperty<bool> CanCreateForActiveTab { get; }
    public BindableReactiveProperty<bool> CanImportForActiveTab { get; }
    public BindableReactiveProperty<string> CreateButtonLabel { get; }
    public BindableReactiveProperty<string> NewKeyWatermark { get; }
    public BindableReactiveProperty<bool> CanDeleteSelected { get; }
    public BindableReactiveProperty<bool> CanRenameSelected { get; }
    public BindableReactiveProperty<bool> IsRenamingSelected { get; }
    public BindableReactiveProperty<string> RenameInputText { get; }

    public ReactiveCommand<Unit> OpenSelectedCommand { get; }
    public ReactiveCommand<Unit> DeleteSelectedCommand { get; }
    public ReactiveCommand<Unit> BeginRenameSelectedCommand { get; }
    public ReactiveCommand<Unit> CommitRenameSelectedCommand { get; }
    public ReactiveCommand<Unit> CancelRenameCommand { get; }
    public ReactiveCommand<Unit> CreateActiveResourceCommand { get; }
    public ReactiveCommand<Unit> ImportExistingResourceCommand { get; }
    public ReactiveCommand<Unit> CreateModelListCommand { get; }
    public ReactiveCommand<Unit> CreateSoundListCommand { get; }
    public ReactiveCommand<Unit> CreateCrossSectionListCommand { get; }
    public ReactiveCommand<Unit> CreateLaneLayoutCommand { get; }

    public AssetBrowserToolViewModel(
        WorldWorkspaceService workspace,
        Action<AssetBrowserEntry> openCallback,
        Action<AssetBrowserEntry>? deletedCallback = null,
        IFileDialogService? dialogService = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(openCallback);

        Workspace = workspace;
        OpenCallback = openCallback;
        DeletedCallback = deletedCallback;
        DialogService = dialogService ?? new NullFileDialogService();

        SelectedItem = new BindableReactiveProperty<AssetBrowserEntry?>(null).AddTo(Disposables);
        NewResourceKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedTabIndex = new BindableReactiveProperty<int>(0).AddTo(Disposables);
        CanCreateForActiveTab = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CanImportForActiveTab = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        CreateButtonLabel = new BindableReactiveProperty<string>("+ 追加").AddTo(Disposables);
        NewKeyWatermark = new BindableReactiveProperty<string>("新規キー / ファイル名...").AddTo(Disposables);
        CanDeleteSelected = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CanRenameSelected = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsRenamingSelected = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        RenameInputText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        OpenSelectedCommand = new ReactiveCommand<Unit>(_ =>
        {
            if (SelectedItem.Value is not null)
            {
                OpenCallback(SelectedItem.Value);
            }
        }).AddTo(Disposables);

        DeleteSelectedCommand = new ReactiveCommand<Unit>(_ =>
        {
            if (SelectedItem.Value is not null)
            {
                DeleteEntry(SelectedItem.Value);
            }
        }).AddTo(Disposables);

        BeginRenameSelectedCommand = new ReactiveCommand<Unit>(_ => BeginRenameSelected()).AddTo(Disposables);
        CommitRenameSelectedCommand = new ReactiveCommand<Unit>(_ => CommitRenameSelected()).AddTo(Disposables);
        CancelRenameCommand = new ReactiveCommand<Unit>(_ => IsRenamingSelected.Value = false).AddTo(Disposables);

        CreateActiveResourceCommand = new ReactiveCommand<Unit>(_ => CreateForActiveTab()).AddTo(Disposables);
        ImportExistingResourceCommand = new ReactiveCommand<Unit>(u => { _ = ImportForActiveTabAsync(); }).AddTo(Disposables);
        CreateModelListCommand = new ReactiveCommand<Unit>(_ => CreateNewModelList()).AddTo(Disposables);
        CreateSoundListCommand = new ReactiveCommand<Unit>(_ => CreateNewSoundList()).AddTo(Disposables);
        CreateCrossSectionListCommand = new ReactiveCommand<Unit>(_ => CreateNewCrossSectionList()).AddTo(Disposables);
        CreateLaneLayoutCommand = new ReactiveCommand<Unit>(_ => CreateNewLaneLayout()).AddTo(Disposables);

        SelectedItem.Subscribe(entry =>
        {
            CanDeleteSelected.Value = entry is not null && CanDeleteEntry(entry);
            CanRenameSelected.Value = entry is not null && CanRenameEntry(entry);
            if (entry is null || !CanRenameSelected.Value)
            {
                IsRenamingSelected.Value = false;
            }
        }).AddTo(Disposables);
        SelectedTabIndex.Subscribe(_ =>
        {
            SelectedItem.Value = null;
            IsRenamingSelected.Value = false;
            UpdateActiveTabCreateUi();
            SyncActiveTabItems();
        }).AddTo(Disposables);
        Workspace.ProjectRevision.Subscribe(_ => Rebuild()).AddTo(Disposables);

        UpdateActiveTabCreateUi();
        Rebuild();
    }

    public void OpenEntry(AssetBrowserEntry entry)
    {
        OpenCallback(entry);
    }

    public bool CanDeleteEntry(AssetBrowserEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind switch
        {
            AssetBrowserItemKind.ModelList => true,
            AssetBrowserItemKind.SoundList => true,
            AssetBrowserItemKind.CrossSectionList => true,
            AssetBrowserItemKind.LaneLayout => true,
            AssetBrowserItemKind.SplineTemplate => true,
            AssetBrowserItemKind.JunctionTemplate => true,
            _ => false,
        };
    }

    public bool CanRenameEntry(AssetBrowserEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Kind switch
        {
            AssetBrowserItemKind.LaneLayout => true,
            AssetBrowserItemKind.SplineTemplate => !entry.IsProtected,
            AssetBrowserItemKind.JunctionTemplate => !entry.IsProtected,
            AssetBrowserItemKind.ModelList => !entry.IsProtected,
            AssetBrowserItemKind.SoundList => !entry.IsProtected,
            AssetBrowserItemKind.CrossSectionList => !entry.IsProtected,
            AssetBrowserItemKind.Environment => !entry.IsProtected,
            _ => false,
        };
    }

    public void BeginRenameSelected()
    {
        AssetBrowserEntry? entry = SelectedItem.Value;
        if (entry is null || !CanRenameEntry(entry))
        {
            return;
        }

        RenameInputText.Value = entry.Kind is AssetBrowserItemKind.LaneLayout or AssetBrowserItemKind.SplineTemplate or AssetBrowserItemKind.JunctionTemplate
            ? entry.Key
            : Path.GetFileName(entry.RelativePath);
        IsRenamingSelected.Value = true;
    }

    public bool CommitRenameSelected()
    {
        AssetBrowserEntry? entry = SelectedItem.Value;
        if (entry is null || !CanRenameEntry(entry))
        {
            return false;
        }

        string nextName = RenameInputText.Value;
        bool ok = entry.Kind switch
        {
            AssetBrowserItemKind.LaneLayout => Workspace.RenameLaneLayout(entry.Key, nextName),
            AssetBrowserItemKind.SplineTemplate => Workspace.RenameSplineTemplate(entry.Key, nextName),
            AssetBrowserItemKind.JunctionTemplate => Workspace.RenameJunctionTemplate(entry.Key, nextName),
            AssetBrowserItemKind.ModelList => Workspace.RenameAssetFile(AssetRenameKind.ModelList, entry.RelativePath, nextName),
            AssetBrowserItemKind.SoundList => Workspace.RenameAssetFile(AssetRenameKind.SoundList, entry.RelativePath, nextName),
            AssetBrowserItemKind.CrossSectionList => Workspace.RenameAssetFile(AssetRenameKind.CrossSectionList, entry.RelativePath, nextName),
            AssetBrowserItemKind.Environment => Workspace.RenameAssetFile(AssetRenameKind.Environment, entry.RelativePath, nextName),
            _ => false,
        };

        if (ok)
        {
            IsRenamingSelected.Value = false;
        }

        return ok;
    }

    public bool DeleteEntry(AssetBrowserEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!CanDeleteEntry(entry))
        {
            return false;
        }

        bool removed = entry.Kind switch
        {
            AssetBrowserItemKind.ModelList => Workspace.RemoveModelList(entry.RelativePath),
            AssetBrowserItemKind.SoundList => Workspace.RemoveSoundList(entry.RelativePath),
            AssetBrowserItemKind.CrossSectionList => Workspace.RemoveCrossSectionList(entry.RelativePath),
            AssetBrowserItemKind.LaneLayout => Workspace.RemoveLaneLayout(entry.Key),
            AssetBrowserItemKind.SplineTemplate => Workspace.RemoveSplineTemplate(entry.Key),
            AssetBrowserItemKind.JunctionTemplate => Workspace.RemoveJunctionTemplate(entry.Key),
            _ => false,
        };

        if (removed)
        {
            if (SelectedItem.Value == entry)
            {
                SelectedItem.Value = null;
            }

            DeletedCallback?.Invoke(entry);
        }

        return removed;
    }

    private void UpdateActiveTabCreateUi()
    {
        switch (SelectedTabIndex.Value)
        {
            case 0:
                CanCreateForActiveTab.Value = false;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ 追加";
                NewKeyWatermark.Value = "既存の環境設定 (.xml) を読込可能";
                break;

            case 1:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ モデルリスト";
                NewKeyWatermark.Value = "新規ファイル名 (例: Models_Sub.txt)";
                break;

            case 2:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ サウンドリスト";
                NewKeyWatermark.Value = "新規ファイル名 (例: Sounds_Sub.txt)";
                break;

            case 3:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ 進路レイアウト";
                NewKeyWatermark.Value = "新規/読込キー (例: Arterial4Lane)";
                break;

            case 4:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ 断面リスト";
                NewKeyWatermark.Value = "新規ファイル名 (例: CrossSections_Sub.txt)";
                break;

            case 5:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ スプラインテンプレート";
                NewKeyWatermark.Value = "新規/読込キー (例: SplineRoad1)";
                break;

            case 6:
                CanCreateForActiveTab.Value = true;
                CanImportForActiveTab.Value = true;
                CreateButtonLabel.Value = "+ ジャンクション";
                NewKeyWatermark.Value = "新規/読込キー (例: TIntersection1)";
                break;

            default:
                CanCreateForActiveTab.Value = false;
                CanImportForActiveTab.Value = false;
                CreateButtonLabel.Value = "+ 追加";
                NewKeyWatermark.Value = "新規キー / ファイル名...";
                break;
        }
    }

    private async Task ImportForActiveTabAsync()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string initialDir = SelectedTabIndex.Value switch
        {
            5 => Directory.Exists(Path.Combine(project.WorldDirectory, "Templates", "Splines"))
                ? Path.Combine(project.WorldDirectory, "Templates", "Splines")
                : project.WorldDirectory,
            6 => Directory.Exists(Path.Combine(project.WorldDirectory, "Templates", "Junctions"))
                ? Path.Combine(project.WorldDirectory, "Templates", "Junctions")
                : project.WorldDirectory,
            _ => project.WorldDirectory,
        };

        (string title, string filterName, string[] extensions) = SelectedTabIndex.Value switch
        {
            0 => ("既存の環境設定 XML を選択", "Environment XML", new[] { "*.xml" }),
            1 => ("既存のモデルリスト (.txt) を選択", "Model List", new[] { "*.txt" }),
            2 => ("既存のサウンドリスト (.txt) を選択", "Sound List", new[] { "*.txt" }),
            3 => ("既存の進路レイアウト XML を選択", "LaneLayout XML", new[] { "*.xml" }),
            4 => ("既存の断面リスト (.txt) を選択", "CrossSection List", new[] { "*.txt" }),
            5 => ("既存のスプラインテンプレート CSX を選択", "SplineTemplate CSX", new[] { "*.csx" }),
            6 => ("既存のジャンクションテンプレート CSX を選択", "JunctionTemplate CSX", new[] { "*.csx" }),
            _ => (string.Empty, string.Empty, Array.Empty<string>()),
        };

        if (extensions.Length == 0)
        {
            return;
        }

        IReadOnlyList<string> pickedFiles = await DialogService.PickAssetFilesAsync(title, initialDir, filterName, extensions);
        if (0 < pickedFiles.Count)
        {
            ImportExistingFromFiles(SelectedTabIndex.Value, pickedFiles);
        }
    }

    public bool ImportExistingFromFile(int tabIndex, string filePath)
    {
        return ImportExistingFromFiles(tabIndex, new string[] { filePath }) == 1;
    }

    public int ImportExistingFromFiles(int tabIndex, IReadOnlyList<string> filePaths)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        if (filePaths.Count == 0)
        {
            return 0;
        }

        string desiredKey = filePaths.Count == 1 ? NewResourceKey.Value.Trim() : string.Empty;
        int importedCount = 0;
        AssetBrowserEntry? lastImportedEntry = null;

        foreach (string rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            AssetBrowserEntry? entry = ImportSingleExistingFile(tabIndex, rawPath, desiredKey);
            if (entry is not null)
            {
                importedCount++;
                lastImportedEntry = entry;
            }
        }

        if (0 < importedCount)
        {
            NewResourceKey.Value = string.Empty;
            if (lastImportedEntry is not null)
            {
                OpenCallback(lastImportedEntry);
            }

            if (1 < importedCount)
            {
                Workspace.LastStatusMessage.Value = $"{importedCount} 件の既存ファイルを追加しました。";
            }
        }

        return importedCount;
    }

    private AssetBrowserEntry? ImportSingleExistingFile(int tabIndex, string filePath, string desiredKey)
    {
        switch (tabIndex)
        {
            case 0:
                return Workspace.ImportExistingEnvironment(filePath, out string? envRel) && envRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.Environment, Path.GetFileNameWithoutExtension(envRel), envRel, false)
                    : null;

            case 1:
                return Workspace.ImportExistingModelList(filePath, out string? modelRel) && modelRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.ModelList, Path.GetFileName(modelRel), modelRel, false)
                    : null;

            case 2:
                return Workspace.ImportExistingSoundList(filePath, out string? soundRel) && soundRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.SoundList, Path.GetFileName(soundRel), soundRel, false)
                    : null;

            case 3:
                return Workspace.ImportExistingLaneLayout(filePath, desiredKey, out string? layoutKey, out string? layoutRel)
                    && layoutKey is not null && layoutRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.LaneLayout, layoutKey, layoutRel, false)
                    : null;

            case 4:
                return Workspace.ImportExistingCrossSectionList(filePath, out string? csListRel) && csListRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.CrossSectionList, Path.GetFileName(csListRel), csListRel, false)
                    : null;

            case 5:
                return Workspace.ImportExistingSplineTemplate(filePath, desiredKey, out string? tplKey, out string? tplRel)
                    && tplKey is not null && tplRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.SplineTemplate, tplKey, tplRel, false)
                    : null;

            case 6:
                return Workspace.ImportExistingJunctionTemplate(filePath, desiredKey, out string? jtKey, out string? jtRel)
                    && jtKey is not null && jtRel is not null
                    ? new AssetBrowserEntry(AssetBrowserItemKind.JunctionTemplate, jtKey, jtRel, false)
                    : null;

            default:
                return null;
        }
    }

    private void CreateForActiveTab()
    {
        switch (SelectedTabIndex.Value)
        {
            case 1:
                CreateNewModelList();
                break;
            case 2:
                CreateNewSoundList();
                break;
            case 3:
                CreateNewLaneLayout();
                break;
            case 4:
                CreateNewCrossSectionList();
                break;
            case 5:
                CreateNewSplineTemplate();
                break;
            case 6:
                CreateNewJunctionTemplate();
                break;
        }
    }

    private void CreateNewModelList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string relPath = BuildUniqueListPath(NewResourceKey.Value, "Models", key => project.ModelLists.ContainsKey(key));
        if (Workspace.AddNewModelList(relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.ModelList, Path.GetFileName(relPath), relPath, false));
        }
    }

    private void CreateNewSoundList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string relPath = BuildUniqueListPath(NewResourceKey.Value, "Sounds", key => project.SoundLists.ContainsKey(key));
        if (Workspace.AddNewSoundList(relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.SoundList, Path.GetFileName(relPath), relPath, false));
        }
    }

    private void CreateNewCrossSectionList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string relPath = BuildUniqueListPath(NewResourceKey.Value, "CrossSections", key => project.CrossSectionLists.ContainsKey(key));
        if (Workspace.AddNewCrossSectionList(relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.CrossSectionList, Path.GetFileName(relPath), relPath, false));
        }
    }

    private static string BuildUniqueListPath(string rawInput, string baseName, Func<string, bool> exists)
    {
        string trimmed = rawInput.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            string withExt = Path.HasExtension(trimmed) ? trimmed : $"{trimmed}.txt";
            return WorldProject.NormalizeRelativePath(withExt);
        }

        return UniqueKeyUtilities.BuildUniqueFileName(baseName, ".txt", exists);
    }

    private void CreateNewLaneLayout()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string key = NewResourceKey.Value.Trim();
        if (string.IsNullOrEmpty(key))
        {
            key = UniqueKeyUtilities.GenerateNumberedKey("Layout", project.LaneLayouts.Keys, startIndex: project.LaneLayouts.Count + 1);
        }

        string relPath = $"LaneLayouts/{key}.xml";
        if (Workspace.AddNewLaneLayout(key, relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.LaneLayout, key, relPath, false));
        }
    }

    private void CreateNewSplineTemplate()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string key = NewResourceKey.Value.Trim();
        if (string.IsNullOrEmpty(key))
        {
            key = UniqueKeyUtilities.GenerateNumberedKey("Spline", project.SplineTemplates.Keys, startIndex: project.SplineTemplates.Count + 1);
        }

        string relPath = Serialization.Storage.WorldProjectStorage.BuildSplineTemplateRelativePath(key);
        if (Workspace.AddNewSplineTemplate(key, relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.SplineTemplate, key, relPath, false));
        }
    }

    private void CreateNewJunctionTemplate()
    {
        if (Workspace.CreateNewJunctionTemplate(NewResourceKey.Value, out string? key, out string? relPath)
            && !string.IsNullOrEmpty(key)
            && !string.IsNullOrEmpty(relPath))
        {
            NewResourceKey.Value = string.Empty;
            OpenCallback(new AssetBrowserEntry(AssetBrowserItemKind.JunctionTemplate, key, relPath, false));
        }
    }

    private void Rebuild()
    {
        Items.Clear();
        BasicItems.Clear();
        ModelListItems.Clear();
        SoundListItems.Clear();
        CrossSectionListItems.Clear();
        LaneLayoutItems.Clear();
        SplineTemplateItems.Clear();
        JunctionTemplateItems.Clear();

        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            SelectedItem.Value = null;
            return;
        }

        string worldInfoName = string.IsNullOrEmpty(project.WorldInfoFilePath)
            ? "WorldInfo.xml"
            : Path.GetFileName(project.WorldInfoFilePath);

        AddCategorizedEntry(new AssetBrowserEntry(
            AssetBrowserItemKind.WorldSettings,
            "ワールド設定",
            $"{worldInfoName} + {project.Init.RelativePath}",
            project.IsProtected(project.Init.RelativePath)));

        foreach (ModelListDocument m in project.ModelLists.Values.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.ModelList, m.BundleKey ?? Path.GetFileName(m.RelativePath), m.RelativePath, false));
        }

        foreach (SoundListDocument s in project.SoundLists.Values.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.SoundList, s.BundleKey ?? Path.GetFileName(s.RelativePath), s.RelativePath, false));
        }

        foreach (CrossSectionListDocument csList in project.CrossSectionLists.Values.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.CrossSectionList, Path.GetFileName(csList.RelativePath), csList.RelativePath, false));
        }

        foreach (EnvironmentProfileDocument env in project.Environments.Values.OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.Environment, Path.GetFileNameWithoutExtension(env.RelativePath), env.RelativePath, false));
        }

        foreach (LaneLayoutDocument layout in project.LaneLayouts.Values.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            string subtitle = layout.IsOppositionDerived
                ? $"反転元: {layout.OppositionBaseKey}"
                : layout.RelativePath;
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.LaneLayout, layout.Key, subtitle, layout.IsOppositionDerived));
        }

        foreach (SplineTemplateDocument st in project.SplineTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.SplineTemplate, st.Key, st.RelativePath, project.IsProtected(st.RelativePath)));
        }

        foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            AddCategorizedEntry(new AssetBrowserEntry(AssetBrowserItemKind.JunctionTemplate, jt.Key, jt.RelativePath, project.IsProtected(jt.RelativePath)));
        }

        if (SelectedItem.Value is not null)
        {
            CanDeleteSelected.Value = CanDeleteEntry(SelectedItem.Value);
            CanRenameSelected.Value = CanRenameEntry(SelectedItem.Value);
        }
        else
        {
            CanDeleteSelected.Value = false;
            CanRenameSelected.Value = false;
        }

        SyncActiveTabItems();
    }

    private void SyncActiveTabItems()
    {
        ObservableCollection<AssetBrowserEntry> source = SelectedTabIndex.Value switch
        {
            0 => BasicItems,
            1 => ModelListItems,
            2 => SoundListItems,
            3 => LaneLayoutItems,
            4 => CrossSectionListItems,
            5 => SplineTemplateItems,
            6 => JunctionTemplateItems,
            _ => BasicItems,
        };

        ActiveTabItems.Clear();
        foreach (AssetBrowserEntry entry in source)
        {
            ActiveTabItems.Add(entry);
        }
    }

    private void AddCategorizedEntry(AssetBrowserEntry entry)
    {
        Items.Add(entry);
        switch (entry.Kind)
        {
            case AssetBrowserItemKind.WorldSettings:
            case AssetBrowserItemKind.Environment:
                BasicItems.Add(entry);
                break;
            case AssetBrowserItemKind.ModelList:
                ModelListItems.Add(entry);
                break;
            case AssetBrowserItemKind.SoundList:
                SoundListItems.Add(entry);
                break;
            case AssetBrowserItemKind.CrossSectionList:
                CrossSectionListItems.Add(entry);
                break;
            case AssetBrowserItemKind.LaneLayout:
                LaneLayoutItems.Add(entry);
                break;
            case AssetBrowserItemKind.SplineTemplate:
                SplineTemplateItems.Add(entry);
                break;
            case AssetBrowserItemKind.JunctionTemplate:
                JunctionTemplateItems.Add(entry);
                break;
        }
    }

    public void Dispose()
    {
        Disposables.Dispose();
    }
}
