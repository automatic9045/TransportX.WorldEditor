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
    public async Task NewStandaloneTemplateAsync(bool isJunction)
    {
        if (Workspace.IsVerificationStarting.Value)
        {
            return;
        }

        if (!await ConfirmSwitchToStandaloneIfNeededAsync())
        {
            return;
        }

        string initialDir = Workspace.CurrentProject.Value?.WorldDirectory ?? string.Empty;
        string suggestedName = isJunction ? "Junction1.csx" : "Spline1.csx";
        string title = isJunction ? "新規ジャンクションテンプレートの保存先を選択" : "新規スプラインテンプレートの保存先を選択";
        string? filePath = await DialogService.PickSaveFileAsync(title, initialDir, suggestedName, "テンプレート CSX", ["*.csx"]);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        CreateAndOpenStandaloneTemplate(filePath, isJunction);
    }

    public async Task OpenStandaloneTemplateAsync()
    {
        if (Workspace.IsVerificationStarting.Value)
        {
            return;
        }

        if (!await ConfirmSwitchToStandaloneIfNeededAsync())
        {
            return;
        }

        string initialDir = Workspace.CurrentProject.Value?.WorldDirectory ?? string.Empty;
        string? filePath = await DialogService.PickAssetFileAsync(
            "テンプレートファイル (.csx) を開く",
            initialDir,
            "テンプレート CSX",
            ["*.csx"]);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        OpenStandaloneTemplateFromPath(filePath);
    }

    public async Task ImportStandaloneTemplateAsync()
    {
        if (Workspace.IsVerificationStarting.Value)
        {
            return;
        }

        if (!await ConfirmSwitchToStandaloneIfNeededAsync())
        {
            return;
        }

        string initialDir = Workspace.CurrentProject.Value?.WorldDirectory ?? string.Empty;
        string? filePath = await DialogService.PickAssetFileAsync(
            "手書きテンプレートファイル (.csx) をインポート",
            initialDir,
            "テンプレート CSX",
            ["*.csx"]);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        await ImportStandaloneTemplateFromPathAsync(filePath);
    }

    public EditorDocumentBase? CreateAndOpenStandaloneTemplate(string filePath, bool isJunction)
    {
        if (!Workspace.IsStandaloneMode.Value)
        {
            DockFactory.CloseDynamicDocuments();
            EnsureStandaloneLayout();
        }

        if (!Workspace.CreateNewStandaloneTemplate(filePath, isJunction, out string? templateKey, out _)
            || string.IsNullOrEmpty(templateKey))
        {
            return null;
        }

        return OpenTemplateDocumentByKey(isJunction, templateKey);
    }

    public EditorDocumentBase? OpenStandaloneTemplateFromPath(string filePath)
    {
        if (!Workspace.OpenStandaloneTemplate(filePath, out bool isJunction, out string? templateKey, out _)
            || string.IsNullOrEmpty(templateKey))
        {
            return null;
        }

        EnsureStandaloneLayoutAndClearWorldDocs();
        return OpenTemplateDocumentByKey(isJunction, templateKey);
    }

    public async Task<IReadOnlyList<EditorDocumentBase>> ImportStandaloneTemplateFromPathAsync(string filePath)
    {
        if (!Workspace.InspectStandaloneImportCandidates(
                filePath,
                out IReadOnlyList<StandaloneImportCandidate> candidates,
                out IReadOnlyList<string> loadDirectives,
                out IReadOnlyList<Serialization.Diagnostics.ParseDiagnostic> diagnostics,
                out _))
        {
            return Array.Empty<EditorDocumentBase>();
        }

        IReadOnlyList<StandaloneImportCandidate> selected = candidates;
        if (1 < candidates.Count && SelectImportTemplatesPrompt is not null)
        {
            IReadOnlyList<StandaloneImportCandidate>? picked = await SelectImportTemplatesPrompt(filePath, candidates);
            if (picked is null || picked.Count == 0)
            {
                Workspace.LastStatusMessage.Value = "テンプレートのインポートをキャンセルしました。";
                return Array.Empty<EditorDocumentBase>();
            }

            selected = picked;
        }

        if (!Workspace.AttachImportedStandaloneTemplates(
                filePath,
                selected,
                candidates.Count,
                loadDirectives,
                diagnostics,
                out IReadOnlyList<(bool IsJunction, string Key)> imported)
            || imported.Count == 0)
        {
            return Array.Empty<EditorDocumentBase>();
        }

        EnsureStandaloneLayoutAndClearWorldDocs();

        List<EditorDocumentBase> opened = new(imported.Count);
        foreach ((bool isJunction, string templateKey) in imported)
        {
            opened.Add(OpenTemplateDocumentByKey(isJunction, templateKey));
        }

        return opened;
    }

    public EditorDocumentBase? ImportStandaloneTemplateFromPath(string filePath)
    {
        bool wasStandalone = Workspace.IsStandaloneMode.Value;
        if (!Workspace.ImportStandaloneTemplate(filePath, out bool isJunction, out string? templateKey, out _)
            || string.IsNullOrEmpty(templateKey))
        {
            return null;
        }

        if (!wasStandalone)
        {
            DockFactory.CloseDynamicDocuments();
            EnsureStandaloneLayout();
        }

        return OpenTemplateDocumentByKey(isJunction, templateKey);
    }

    private async Task<bool> ConfirmSwitchToStandaloneIfNeededAsync()
    {
        WorldProject? current = Workspace.CurrentProject.Value;
        if (current is not null && !current.IsStandalone)
        {
            return await ResolveExitAsync();
        }

        return true;
    }

    private EditorDocumentBase OpenTemplateDocumentByKey(bool isJunction, string templateKey)
    {
        if (isJunction)
        {
            return DockFactory.OpenOrActivateDocument(
                $"Doc_JunctionTemplate_{templateKey}",
                () => new JunctionTemplateEditorDocumentViewModel(Workspace, templateKey));
        }

        return DockFactory.OpenOrActivateDocument(
            $"Doc_SplineTemplate_{templateKey}",
            () => new SplineTemplateEditorDocumentViewModel(Workspace, templateKey));
    }

    private void EnsureStandaloneLayoutAndClearWorldDocs()
    {
        if (DockFactory.IsDockableVisible("ViewportDocument"))
        {
            DockFactory.CloseDynamicDocuments();
            EnsureStandaloneLayout();
        }
    }

    private void EnsureStandaloneLayout()
    {
        if (DockFactory.IsDockableVisible("ViewportDocument"))
        {
            RootDock.Value = DockFactory.CreateStandaloneLayout();
            RefreshToolVisibilityStates();
        }
    }

    private void EnsureWorldLayout()
    {
        if (!DockFactory.IsDockableVisible("ViewportDocument"))
        {
            RootDock.Value = DockFactory.CreateLayout();
            RefreshToolVisibilityStates();
        }
    }

    private async Task<bool> SaveSingleStandaloneTargetAsync(WorldFileTarget target)
    {
        if (Workspace.IsStandaloneTargetPendingSaveAs(target))
        {
            if (!await ResolveStandaloneSaveAsPathAsync(target))
            {
                return false;
            }

            // Reload normalized target in case relative path changed after Save As
            WorldProject? project = Workspace.CurrentProject.Value;
            if (project is not null)
            {
                if (TryGetActiveStandaloneTemplate(out bool isJunction, out string templateKey)
                    && Workspace.TryGetStandaloneTemplateTarget(isJunction, templateKey, out WorldFileTarget updatedTarget))
                {
                    target = updatedTarget;
                }
            }
        }

        WorldProjectSaveResult result = Workspace.SaveStandaloneTarget(target);
        return 0 < result.WrittenFiles.Count;
    }

    private async Task<bool> ResolveStandaloneSaveAsPathAsync(WorldFileTarget target)
    {
        (string initialDir, string suggestedFileName, string templateKey) = Workspace.GetSuggestedStandaloneSaveInfo(target);
        string? chosenPath = await DialogService.PickSaveFileAsync(
            $"テンプレート '{templateKey}' を名前を付けて保存",
            initialDir,
            suggestedFileName,
            "テンプレート CSX",
            ["*.csx"]);

        if (string.IsNullOrWhiteSpace(chosenPath))
        {
            Workspace.LastStatusMessage.Value = $"テンプレート '{templateKey}' の保存をキャンセルしました。";
            return false;
        }

        Workspace.AssignStandaloneSavePath(target, chosenPath);
        return true;
    }

    private bool TryGetActiveStandaloneTemplate(out bool isJunction, out string templateKey)
    {
        return TryExtractStandaloneTemplateIdentity(DockFactory.DocumentDock?.ActiveDockable, out isJunction, out templateKey);
    }

    private static bool TryExtractStandaloneTemplateIdentity(object? dockable, out bool isJunction, out string templateKey)
    {
        if (dockable is SplineTemplateEditorDocumentViewModel splineDoc)
        {
            isJunction = false;
            templateKey = splineDoc.TemplateKey;
            return true;
        }

        if (dockable is JunctionTemplateEditorDocumentViewModel junctionDoc)
        {
            isJunction = true;
            templateKey = junctionDoc.TemplateKey;
            return true;
        }

        isJunction = false;
        templateKey = string.Empty;
        return false;
    }

    private bool OnInterceptCloseDocument(EditorDocumentBase doc)
    {
        if (!Workspace.IsStandaloneMode.Value
            || !TryExtractStandaloneTemplateIdentity(doc, out bool isJunction, out string templateKey))
        {
            return false;
        }

        if (!Workspace.IsStandaloneTemplateDirty(isJunction, templateKey))
        {
            Workspace.RemoveStandaloneTemplate(isJunction, templateKey);
            RefreshHeaderAndUndoState();
            return false;
        }

        _ = HandleCloseDirtyStandaloneTabAsync(doc, isJunction, templateKey);
        return true;
    }

    private async Task HandleCloseDirtyStandaloneTabAsync(EditorDocumentBase doc, bool isJunction, string templateKey)
    {
        string displayTarget = Workspace.TryGetStandaloneTemplateTarget(isJunction, templateKey, out WorldFileTarget target)
            ? target.RelativePath
            : templateKey;

        UnsavedChangesExitChoice choice;
        if (CloseDirtyStandaloneTabPrompt is not null)
        {
            choice = await CloseDirtyStandaloneTabPrompt(templateKey, displayTarget);
        }
        else if (UnsavedChangesPrompt is not null)
        {
            choice = await UnsavedChangesPrompt([displayTarget]);
        }
        else
        {
            choice = UnsavedChangesExitChoice.DiscardAndExit;
        }

        switch (choice)
        {
            case UnsavedChangesExitChoice.SaveAndExit:
                if (Workspace.TryGetStandaloneTemplateTarget(isJunction, templateKey, out WorldFileTarget saveTarget))
                {
                    if (Workspace.IsStandaloneTargetPendingSaveAs(saveTarget))
                    {
                        if (!await ResolveStandaloneSaveAsPathAsync(saveTarget))
                        {
                            return;
                        }

                        if (!Workspace.TryGetStandaloneTemplateTarget(isJunction, templateKey, out saveTarget))
                        {
                            return;
                        }
                    }

                    WorldProjectSaveResult res = Workspace.SaveStandaloneTarget(saveTarget);
                    if (res.WrittenFiles.Count == 0)
                    {
                        return;
                    }
                }

                Workspace.RemoveStandaloneTemplate(isJunction, templateKey);
                DockFactory.ForceCloseDocument(doc);
                RefreshHeaderAndUndoState();
                break;

            case UnsavedChangesExitChoice.DiscardAndExit:
                Workspace.RemoveStandaloneTemplate(isJunction, templateKey);
                DockFactory.ForceCloseDocument(doc);
                RefreshHeaderAndUndoState();
                break;
        }
    }
}
