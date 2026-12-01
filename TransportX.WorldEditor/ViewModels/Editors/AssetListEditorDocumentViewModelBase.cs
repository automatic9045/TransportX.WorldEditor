using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// Shared base ViewModel for TSV asset list documents (<c>Models.txt</c>, <c>Sounds.txt</c>,
/// <c>CrossSections.txt</c>), centralizing dirty title binding, selection/list synchronization guards,
/// field commit hooks, live TSV preview state, and undoable reordering.
/// </summary>
public abstract class AssetListEditorDocumentViewModelBase<TEntry, TRow> : EditorDocumentBase
    where TRow : class
{
    protected readonly WorldWorkspaceService Workspace;
    protected readonly IFileDialogService DialogService;
    protected readonly string DocumentKey;
    protected readonly WorldFileKind FileKind;

    protected bool IsSyncing;
    protected bool IsUpdatingList;
    protected bool IsCommitting;

    public ObservableCollection<TRow> Entries { get; } = new();
    public BindableReactiveProperty<TRow?> SelectedRow { get; }
    public BindableReactiveProperty<bool> HasSelection { get; }
    public BindableReactiveProperty<bool> HasNoEntries { get; }
    public BindableReactiveProperty<string> EntryKey { get; }
    public BindableReactiveProperty<string> LiveTsvPreview { get; }

    public ReactiveCommand<Unit> MoveUpCommand { get; }
    public ReactiveCommand<Unit> MoveDownCommand { get; }

    protected AssetListEditorDocumentViewModelBase(
        WorldWorkspaceService workspace,
        IFileDialogService dialogService,
        string documentKey,
        string idPrefix,
        WorldFileKind fileKind)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(documentKey);

        Workspace = workspace;
        DialogService = dialogService;
        DocumentKey = WorldProject.NormalizeRelativePath(documentKey);
        FileKind = fileKind;
        Id = $"{idPrefix}{DocumentKey}";
        Title = Path.GetFileName(DocumentKey);

        SelectedRow = new BindableReactiveProperty<TRow?>(null).AddTo(Disposables);
        HasSelection = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        HasNoEntries = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        EntryKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        LiveTsvPreview = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        MoveUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedEntry(-1)).AddTo(Disposables);
        MoveDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedEntry(1)).AddTo(Disposables);
    }

    protected void InitializeListEditor()
    {
        SelectedRow.Subscribe(_ =>
        {
            if (!IsUpdatingList)
            {
                SyncInspectorFromSelection();
            }
        }).AddTo(Disposables);

        Workspace.ProjectRevision.Subscribe(_ => SyncListFromModel()).AddTo(Disposables);
        SyncListFromModel();
        BindDirtyTitle(
            Workspace,
            Path.GetFileName(DocumentKey),
            (_, target) => target.Kind == FileKind
                && string.Equals(WorldProject.NormalizeRelativePath(target.RelativePath), DocumentKey, StringComparison.OrdinalIgnoreCase));
    }

    protected void HookFieldCommit<T>(BindableReactiveProperty<T> property)
    {
        property.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncing)
            {
                CommitEdit();
            }
        }).AddTo(Disposables);
    }

    protected WorldFileTarget CreateFileTarget()
    {
        return new WorldFileTarget(FileKind, DocumentKey);
    }

    protected void RunSyncing(Action action)
    {
        IsSyncing = true;
        try
        {
            action();
        }
        finally
        {
            IsSyncing = false;
        }
    }

    protected void RunUpdatingList(Action action)
    {
        IsUpdatingList = true;
        try
        {
            action();
        }
        finally
        {
            IsUpdatingList = false;
        }
    }

    protected void ExecuteCommit(Action action)
    {
        IsCommitting = true;
        try
        {
            action();
        }
        finally
        {
            IsCommitting = false;
        }
    }

    protected void ExecuteMoveEntry(List<TEntry> entries, int oldIndex, int delta, string description)
    {
        int newIndex = oldIndex + delta;
        if (oldIndex < 0 || entries.Count <= oldIndex || newIndex < 0 || entries.Count <= newIndex)
        {
            return;
        }

        TEntry moved = entries[oldIndex];
        WorldFileTarget target = CreateFileTarget();
        Workspace.Execute(new DelegateEditorCommand(
            description,
            InvalidationScope.FullRebuild,
            target,
            () =>
            {
                entries.RemoveAt(oldIndex);
                entries.Insert(newIndex, moved);
            },
            () =>
            {
                entries.RemoveAt(newIndex);
                entries.Insert(oldIndex, moved);
            }));

        if (0 <= newIndex && newIndex < Entries.Count)
        {
            SelectedRow.Value = Entries[newIndex];
        }
    }

    protected abstract void SyncListFromModel();
    protected abstract void SyncInspectorFromSelection();
    protected abstract void CommitEdit();
    protected abstract void MoveSelectedEntry(int delta);
}
