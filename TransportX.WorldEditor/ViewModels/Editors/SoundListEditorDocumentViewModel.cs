using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Serialization.Lists;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Services;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// List row display item for <c>Sounds.txt</c>.
/// </summary>
public sealed class SoundListRowViewModel : INotifyPropertyChanged
{
    private int IndexValue;
    private string KeyValue;
    private string RelativePathValue;
    private bool FileExistsValue;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Index => IndexValue;
    public string Key => KeyValue;
    public string RelativePath => RelativePathValue;
    public bool FileExists => FileExistsValue;

    public SoundListRowViewModel(int index, string key, string relativePath, bool fileExists)
    {
        IndexValue = index;
        KeyValue = key;
        RelativePathValue = relativePath;
        FileExistsValue = fileExists;
    }

    public void Update(int index, string key, string relativePath, bool fileExists)
    {
        if (IndexValue != index)
        {
            IndexValue = index;
            OnPropertyChanged(nameof(Index));
        }

        if (!string.Equals(KeyValue, key, StringComparison.Ordinal))
        {
            KeyValue = key;
            OnPropertyChanged(nameof(Key));
        }

        if (!string.Equals(RelativePathValue, relativePath, StringComparison.Ordinal))
        {
            RelativePathValue = relativePath;
            OnPropertyChanged(nameof(RelativePath));
        }

        if (FileExistsValue != fileExists)
        {
            FileExistsValue = fileExists;
            OnPropertyChanged(nameof(FileExists));
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// Document ViewModel for editing <c>Sounds.txt</c> sound asset lists with file existence check,
/// duplicate, live TSV preview, and Undo/Redo.
/// </summary>
public sealed class SoundListEditorDocumentViewModel : AssetListEditorDocumentViewModelBase<SoundListEntry, SoundListRowViewModel>
{
    public BindableReactiveProperty<string> EntryPath { get; }

    public ReactiveCommand<Unit> AddCommand { get; }
    public ReactiveCommand<Unit> DuplicateCommand { get; }
    public ReactiveCommand<Unit> RemoveCommand { get; }
    public ReactiveCommand<Unit> BrowseFileCommand { get; }

    public SoundListEditorDocumentViewModel(
        WorldWorkspaceService workspace,
        IFileDialogService dialogService,
        string documentKey)
        : base(workspace, dialogService, documentKey, "Doc_Sounds_", WorldFileKind.SoundsTxt)
    {
        EntryPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        HookFieldCommit(EntryKey);
        HookFieldCommit(EntryPath);

        AddCommand = new ReactiveCommand<Unit>(_ => AddEntry()).AddTo(Disposables);
        DuplicateCommand = new ReactiveCommand<Unit>(_ => DuplicateEntry()).AddTo(Disposables);
        RemoveCommand = new ReactiveCommand<Unit>(_ => RemoveEntry()).AddTo(Disposables);
        BrowseFileCommand = new ReactiveCommand<Unit>(u => { _ = BrowseSoundFileAsync(); }).AddTo(Disposables);

        InitializeListEditor();
    }

    private SoundListDocument? GetDocument()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        return project is not null && project.SoundLists.TryGetValue(DocumentKey, out SoundListDocument? doc) ? doc : null;
    }

    private void AddEntry()
    {
        SoundListDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        int n = doc.Entries.Count + 1;
        string key = $"Sound_{n:D3}";
        while (doc.Entries.Any(e => string.Equals(e.Key, key, StringComparison.Ordinal)))
        {
            n++;
            key = $"Sound_{n:D3}";
        }

        SoundListEntry entry = new(key, $"Sounds/{key}.wav");
        WorldFileTarget target = CreateFileTarget();
        Workspace.Execute(new DelegateEditorCommand(
            $"サウンド '{entry.Key}' を追加",
            InvalidationScope.FullRebuild,
            target,
            () => doc.Entries.Add(entry),
            () => doc.Entries.Remove(entry)));

        SelectedRow.Value = Entries.LastOrDefault();
    }

    private void DuplicateEntry()
    {
        SoundListDocument? doc = GetDocument();
        SoundListRowViewModel? selected = SelectedRow.Value;
        if (doc is null || selected is null || selected.Index < 0 || doc.Entries.Count <= selected.Index)
        {
            return;
        }

        SoundListEntry source = doc.Entries[selected.Index];
        string copyKey = $"{source.Key}_Copy";
        int suffix = 2;
        while (doc.Entries.Any(e => string.Equals(e.Key, copyKey, StringComparison.Ordinal)))
        {
            copyKey = $"{source.Key}_Copy{suffix}";
            suffix++;
        }

        SoundListEntry copy = new(copyKey, source.RelativePath);
        int insertAt = selected.Index + 1;
        WorldFileTarget target = CreateFileTarget();
        Workspace.Execute(new DelegateEditorCommand(
            $"サウンド '{source.Key}' を複製",
            InvalidationScope.FullRebuild,
            target,
            () => doc.Entries.Insert(insertAt, copy),
            () => doc.Entries.RemoveAt(insertAt)));

        if (0 <= insertAt && insertAt < Entries.Count)
        {
            SelectedRow.Value = Entries[insertAt];
        }
    }

    private void RemoveEntry()
    {
        SoundListDocument? doc = GetDocument();
        SoundListRowViewModel? selected = SelectedRow.Value;
        if (doc is null || selected is null || selected.Index < 0 || doc.Entries.Count <= selected.Index)
        {
            return;
        }

        int idx = selected.Index;
        SoundListEntry removed = doc.Entries[idx];
        WorldFileTarget target = CreateFileTarget();
        Workspace.Execute(new DelegateEditorCommand(
            $"サウンド '{removed.Key}' を削除",
            InvalidationScope.FullRebuild,
            target,
            () => doc.Entries.RemoveAt(idx),
            () => doc.Entries.Insert(idx, removed)));
    }

    protected override void MoveSelectedEntry(int delta)
    {
        SoundListDocument? doc = GetDocument();
        SoundListRowViewModel? selected = SelectedRow.Value;
        if (doc is null || selected is null || selected.Index < 0 || doc.Entries.Count <= selected.Index)
        {
            return;
        }

        SoundListEntry moved = doc.Entries[selected.Index];
        ExecuteMoveEntry(doc.Entries, selected.Index, delta, $"サウンド '{moved.Key}' の定義順を変更");
    }

    protected override void CommitEdit()
    {
        SoundListDocument? doc = GetDocument();
        SoundListRowViewModel? selected = SelectedRow.Value;
        if (doc is null || selected is null || selected.Index < 0 || doc.Entries.Count <= selected.Index)
        {
            return;
        }

        int idx = selected.Index;
        SoundListEntry oldEntry = doc.Entries[idx];
        SoundListEntry newEntry = new(EntryKey.Value.Trim(), EntryPath.Value.Trim());
        if (oldEntry == newEntry)
        {
            return;
        }

        WorldFileTarget target = CreateFileTarget();
        ExecuteCommit(() =>
        {
            Workspace.Execute(new DelegateEditorCommand(
                $"サウンド '{oldEntry.Key}' を編集",
                InvalidationScope.FullRebuild,
                target,
                () => doc.Entries[idx] = newEntry,
                () => doc.Entries[idx] = oldEntry));
        });
    }

    private async Task BrowseSoundFileAsync()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        SoundListDocument? doc = GetDocument();
        if (project is null || doc is null || SelectedRow.Value is null)
        {
            return;
        }

        string listDir = WorldProjectStorage.GetListDirectory(project.WorldDirectory, doc.RelativePath);
        string? picked = await DialogService.PickAssetFileAsync(
            "サウンドファイルを選択",
            listDir,
            "Audio",
            new string[] { "*.wav", "*.ogg", "*.mp3" });

        if (!string.IsNullOrEmpty(picked))
        {
            EntryPath.Value = Path.GetRelativePath(listDir, picked).Replace('\\', '/');
        }
    }

    protected override void SyncListFromModel()
    {
        int prevIndex = SelectedRow.Value?.Index ?? -1;
        WorldProject? project = Workspace.CurrentProject.Value;
        SoundListDocument? doc = GetDocument();

        string? listDir = project is not null && doc is not null
            ? WorldProjectStorage.GetListDirectory(project.WorldDirectory, doc.RelativePath)
            : null;

        if (project is not null && doc is not null && listDir is not null && Entries.Count == doc.Entries.Count)
        {
            for (int i = 0; i < doc.Entries.Count; i++)
            {
                SoundListEntry entry = doc.Entries[i];
                bool exists = !string.IsNullOrWhiteSpace(entry.RelativePath)
                    && File.Exists(Path.GetFullPath(Path.Combine(listDir, entry.RelativePath)));
                Entries[i].Update(i, entry.Key, entry.RelativePath, exists);
            }
        }
        else
        {
            RunUpdatingList(() =>
            {
                Entries.Clear();
                if (project is not null && doc is not null && listDir is not null)
                {
                    for (int i = 0; i < doc.Entries.Count; i++)
                    {
                        SoundListEntry entry = doc.Entries[i];
                        bool exists = !string.IsNullOrWhiteSpace(entry.RelativePath)
                            && File.Exists(Path.GetFullPath(Path.Combine(listDir, entry.RelativePath)));
                        Entries.Add(new SoundListRowViewModel(i, entry.Key, entry.RelativePath, exists));
                    }
                }

                SelectedRow.Value = 0 <= prevIndex && prevIndex < Entries.Count
                    ? Entries[prevIndex]
                    : Entries.FirstOrDefault();
            });
        }

        HasNoEntries.Value = Entries.Count == 0;

        if (IsCommitting && doc is not null && SelectedRow.Value is SoundListRowViewModel activeRow
            && 0 <= activeRow.Index && activeRow.Index < doc.Entries.Count)
        {
            LiveTsvPreview.Value = SoundListSerializer.FormatEntryLine(doc.Entries[activeRow.Index]);
        }
        else if (!IsCommitting)
        {
            SyncInspectorFromSelection();
        }
    }

    protected override void SyncInspectorFromSelection()
    {
        RunSyncing(() =>
        {
            SoundListRowViewModel? row = SelectedRow.Value;
            if (row is null)
            {
                HasSelection.Value = false;
                EntryKey.Value = string.Empty;
                EntryPath.Value = string.Empty;
                LiveTsvPreview.Value = string.Empty;
                return;
            }

            HasSelection.Value = true;
            EntryKey.Value = row.Key;
            EntryPath.Value = row.RelativePath;
            LiveTsvPreview.Value = SoundListSerializer.FormatEntryLine(new SoundListEntry(row.Key, row.RelativePath));
        });
    }
}
