using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dock.Model.Controls;
using Dock.Model.Core;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Serialization.Import;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Dock;
using TransportX.WorldEditor.ViewModels.Editors;

namespace TransportX.WorldEditor.ViewModels;

public sealed partial class MainWindowViewModel
{
    public WorldSettingsDocumentViewModel? OpenWorldSettings()
    {
        if (Workspace.CurrentProject.Value is null)
        {
            return null;
        }

        return DockFactory.OpenOrActivateDocument(
            "Doc_WorldSettings",
            () => new WorldSettingsDocumentViewModel(Workspace, DialogService));
    }

    public ModelListEditorDocumentViewModel? OpenDefaultModelList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        ModelListDocument? doc = project.ModelLists.Values.FirstOrDefault();
        if (doc is null)
        {
            if (Workspace.AddNewModelList("Models.txt"))
            {
                doc = project.ModelLists.Values.FirstOrDefault();
            }
            else
            {
                Workspace.LastStatusMessage.Value = "このワールドにはモデルリストがなく、Init.csx は上書き保護されています。";
                return null;
            }
        }

        if (doc is null)
        {
            return null;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        return DockFactory.OpenOrActivateDocument(
            $"Doc_Models_{normalizedRel}",
            () => new ModelListEditorDocumentViewModel(Workspace, DialogService, normalizedRel));
    }

    public SoundListEditorDocumentViewModel? OpenDefaultSoundList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        SoundListDocument? doc = project.SoundLists.Values.FirstOrDefault();
        if (doc is null)
        {
            if (Workspace.AddNewSoundList("Sounds.txt"))
            {
                doc = project.SoundLists.Values.FirstOrDefault();
            }
            else
            {
                Workspace.LastStatusMessage.Value = "このワールドにはサウンドリスト (Sounds.LoadList) が定義されておらず、Init.csx は上書き保護されています。";
                return null;
            }
        }

        if (doc is null)
        {
            return null;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        return DockFactory.OpenOrActivateDocument(
            $"Doc_Sounds_{normalizedRel}",
            () => new SoundListEditorDocumentViewModel(Workspace, DialogService, normalizedRel));
    }

    public CrossSectionListEditorDocumentViewModel? OpenDefaultCrossSectionList()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        CrossSectionListDocument? doc = project.CrossSectionLists.Values.FirstOrDefault();
        if (doc is null)
        {
            if (Workspace.AddNewCrossSectionList("CrossSections.txt"))
            {
                doc = project.CrossSectionLists.Values.FirstOrDefault();
            }
            else
            {
                Workspace.LastStatusMessage.Value = "このワールドには断面リスト (CrossSections.LoadList) が定義されておらず、Init.csx は上書き保護されています。";
                return null;
            }
        }

        if (doc is null)
        {
            return null;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        return DockFactory.OpenOrActivateDocument(
            $"Doc_CrossSections_{normalizedRel}",
            () => CreateCrossSectionListEditor(normalizedRel));
    }

    public CrossSectionEditorDocumentViewModel? OpenCrossSectionEditor(string crossSectionKey)
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(crossSectionKey) || !project.CrossSections.ContainsKey(crossSectionKey))
        {
            return null;
        }

        return DockFactory.OpenOrActivateDocument(
            $"Doc_CrossSection_{crossSectionKey}",
            () => new CrossSectionEditorDocumentViewModel(Workspace, DialogService, crossSectionKey));
    }

    private CrossSectionListEditorDocumentViewModel CreateCrossSectionListEditor(string normalizedRel)
    {
        return new CrossSectionListEditorDocumentViewModel(
            Workspace,
            DialogService,
            normalizedRel,
            key => _ = OpenCrossSectionEditor(key),
            key => DockFactory.CloseDocumentById($"Doc_CrossSection_{key}"));
    }

    public EnvironmentEditorDocumentViewModel? OpenDefaultEnvironment()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        EnvironmentProfileDocument? doc = project.Environments.Values.FirstOrDefault();
        if (doc is null)
        {
            Workspace.LastStatusMessage.Value = "このワールドに環境設定 (Environment*.xml) が見つかりません。";
            return null;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        return DockFactory.OpenOrActivateDocument(
            $"Doc_Env_{normalizedRel}",
            () => new EnvironmentEditorDocumentViewModel(Workspace, normalizedRel));
    }

    public EditorDocumentBase? OpenAsset(AssetBrowserEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Workspace.CurrentProject.Value is null)
        {
            return null;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(entry.RelativePath);
        switch (entry.Kind)
        {
            case AssetBrowserItemKind.WorldSettings:
                return OpenWorldSettings();

            case AssetBrowserItemKind.ModelList:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_Models_{normalizedRel}",
                    () => new ModelListEditorDocumentViewModel(Workspace, DialogService, normalizedRel));

            case AssetBrowserItemKind.SoundList:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_Sounds_{normalizedRel}",
                    () => new SoundListEditorDocumentViewModel(Workspace, DialogService, normalizedRel));

            case AssetBrowserItemKind.CrossSectionList:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_CrossSections_{normalizedRel}",
                    () => CreateCrossSectionListEditor(normalizedRel));

            case AssetBrowserItemKind.Environment:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_Env_{normalizedRel}",
                    () => new EnvironmentEditorDocumentViewModel(Workspace, normalizedRel));

            case AssetBrowserItemKind.LaneLayout:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_LaneLayout_{entry.Key}",
                    () => new LaneLayoutEditorDocumentViewModel(Workspace, entry.Key));

            case AssetBrowserItemKind.SplineTemplate:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_SplineTemplate_{entry.Key}",
                    () => new SplineTemplateEditorDocumentViewModel(Workspace, entry.Key));

            case AssetBrowserItemKind.JunctionTemplate:
                return DockFactory.OpenOrActivateDocument(
                    $"Doc_JunctionTemplate_{entry.Key}",
                    () => new JunctionTemplateEditorDocumentViewModel(Workspace, entry.Key));

            default:
                Workspace.LastStatusMessage.Value = $"'{entry.Key}' ({entry.Kind}) の詳細GUI編集は次フェーズで接続予定です。";
                return null;
        }
    }

    public void CloseAssetDocument(AssetBrowserEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string normalizedRel = WorldProject.NormalizeRelativePath(entry.RelativePath);
        string? docId = entry.Kind switch
        {
            AssetBrowserItemKind.WorldSettings => "Doc_WorldSettings",
            AssetBrowserItemKind.ModelList => $"Doc_Models_{normalizedRel}",
            AssetBrowserItemKind.SoundList => $"Doc_Sounds_{normalizedRel}",
            AssetBrowserItemKind.CrossSectionList => $"Doc_CrossSections_{normalizedRel}",
            AssetBrowserItemKind.Environment => $"Doc_Env_{normalizedRel}",
            AssetBrowserItemKind.LaneLayout => $"Doc_LaneLayout_{entry.Key}",
            AssetBrowserItemKind.SplineTemplate => $"Doc_SplineTemplate_{entry.Key}",
            AssetBrowserItemKind.JunctionTemplate => $"Doc_JunctionTemplate_{entry.Key}",
            _ => null,
        };

        if (docId is not null)
        {
            DockFactory.CloseDocumentById(docId);
        }

        if (entry.Kind == AssetBrowserItemKind.CrossSectionList)
        {
            CloseOrphanedCrossSectionEditors();
        }
    }

    private void CloseOrphanedCrossSectionEditors()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null || DockFactory.DocumentDock?.VisibleDockables is null)
        {
            return;
        }

        List<CrossSectionEditorDocumentViewModel> openCrossSections = DockFactory.DocumentDock.VisibleDockables
            .OfType<CrossSectionEditorDocumentViewModel>()
            .ToList();
        foreach (CrossSectionEditorDocumentViewModel csDoc in openCrossSections)
        {
            if (!project.CrossSections.ContainsKey(csDoc.CrossSectionKey) && !string.IsNullOrEmpty(csDoc.Id))
            {
                DockFactory.CloseDocumentById(csDoc.Id);
            }
        }
    }

    private void OnAssetRenamed(AssetRenameNotification info)
    {
        string oldNorm = WorldProject.NormalizeRelativePath(info.OldRelativePath);
        string newNorm = WorldProject.NormalizeRelativePath(info.NewRelativePath);

        string oldDocId = info.Kind switch
        {
            AssetRenameKind.ModelList => $"Doc_Models_{oldNorm}",
            AssetRenameKind.SoundList => $"Doc_Sounds_{oldNorm}",
            AssetRenameKind.CrossSectionList => $"Doc_CrossSections_{oldNorm}",
            AssetRenameKind.Environment => $"Doc_Env_{oldNorm}",
            AssetRenameKind.LaneLayout => $"Doc_LaneLayout_{info.OldKey}",
            AssetRenameKind.SplineTemplate => $"Doc_SplineTemplate_{info.OldKey}",
            AssetRenameKind.JunctionTemplate => $"Doc_JunctionTemplate_{info.OldKey}",
            AssetRenameKind.CrossSection => $"Doc_CrossSection_{info.OldKey}",
            _ => string.Empty,
        };

        if (string.IsNullOrEmpty(oldDocId) || !DockFactory.TryGetDocumentState(oldDocId, out bool wasActive))
        {
            return;
        }

        EditorDocumentBase? previousActive = DockFactory.DocumentDock?.ActiveDockable as EditorDocumentBase;
        DockFactory.CloseDocumentById(oldDocId);

        EditorDocumentBase? reopened = info.Kind switch
        {
            AssetRenameKind.ModelList => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.ModelList, info.NewKey, newNorm, false)),
            AssetRenameKind.SoundList => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.SoundList, info.NewKey, newNorm, false)),
            AssetRenameKind.CrossSectionList => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.CrossSectionList, info.NewKey, newNorm, false)),
            AssetRenameKind.Environment => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.Environment, info.NewKey, newNorm, false)),
            AssetRenameKind.LaneLayout => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.LaneLayout, info.NewKey, newNorm, false)),
            AssetRenameKind.SplineTemplate => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.SplineTemplate, info.NewKey, newNorm, false)),
            AssetRenameKind.JunctionTemplate => OpenAsset(new AssetBrowserEntry(AssetBrowserItemKind.JunctionTemplate, info.NewKey, newNorm, false)),
            AssetRenameKind.CrossSection => OpenCrossSectionEditor(info.NewKey),
            _ => null,
        };

        if (wasActive && reopened is not null)
        {
            DockFactory.ActivateDocument(reopened);
        }
        else if (!wasActive && previousActive is not null && !string.Equals(previousActive.Id, oldDocId, StringComparison.Ordinal))
        {
            DockFactory.ActivateDocument(previousActive);
        }
    }
}
