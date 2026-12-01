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
/// Filter category tab in <see cref="SceneHierarchyToolViewModel"/>.
/// </summary>
public enum SceneHierarchyFilterCategory
{
    All = 0,
    Environment = 1,
    Props = 2,
    Network = 3,
}

/// <summary>
/// View-only sort mode in <see cref="SceneHierarchyToolViewModel"/> (does not mutate CSX declaration order).
/// </summary>
public enum SceneHierarchySortMode
{
    Default = 0,
    Name = 1,
    Chunk = 2,
}

/// <summary>
/// Tree/list entry inside <see cref="SceneHierarchyToolViewModel"/>.
/// </summary>
public sealed record SceneItemEntry(
    string Category,
    string Label,
    string SubLabel,
    string? PropId = null,
    string? SplineId = null,
    int BackgroundIndex = -1,
    string? JunctionId = null,
    SceneHierarchyFilterCategory FilterCategory = SceneHierarchyFilterCategory.Environment,
    bool HasChunkCoordinate = false,
    int ChunkX = 0,
    int ChunkZ = 0,
    int DefaultOrder = 0);

/// <summary>
/// Tool ViewModel displaying world scene elements with category tabs, view sorting, text filtering,
/// and two-way Prop/Spline/Junction selection sync.
/// </summary>
public sealed class SceneHierarchyToolViewModel : Tool, IDisposable
{
    private readonly WorldWorkspaceService Workspace;
    private readonly CompositeDisposable Disposables = new();
    private readonly List<SceneItemEntry> AllEntries = new();
    private bool IsSyncingSelection;

    public BindableReactiveProperty<string> FilterText { get; }
    public BindableReactiveProperty<SceneHierarchyFilterCategory> SelectedFilterCategory { get; }
    public BindableReactiveProperty<bool> IsFilterAll { get; }
    public BindableReactiveProperty<bool> IsFilterEnvironment { get; }
    public BindableReactiveProperty<bool> IsFilterProps { get; }
    public BindableReactiveProperty<bool> IsFilterNetwork { get; }
    public BindableReactiveProperty<int> SelectedSortModeIndex { get; }
    public IReadOnlyList<string> SortModeLabels { get; } = ["既定 (CSX順)", "名前順", "チャンク順"];
    public BindableReactiveProperty<SceneItemEntry?> SelectedItem { get; }
    public BindableReactiveProperty<bool> HasOpenProject { get; }
    public ObservableCollection<SceneItemEntry> Items { get; } = new();

    public ReactiveCommand<Unit> SelectFilterAllCommand { get; }
    public ReactiveCommand<Unit> SelectFilterEnvironmentCommand { get; }
    public ReactiveCommand<Unit> SelectFilterPropsCommand { get; }
    public ReactiveCommand<Unit> SelectFilterNetworkCommand { get; }
    public ReactiveCommand<Unit> AddNewPropCommand { get; }
    public ReactiveCommand<Unit> AddNewBackgroundCommand { get; }
    public ReactiveCommand<Unit> AddNewSplineCommand { get; }
    public ReactiveCommand<Unit> AddNewJunctionCommand { get; }

    public SceneHierarchyToolViewModel(WorldWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;

        FilterText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedFilterCategory = new BindableReactiveProperty<SceneHierarchyFilterCategory>(SceneHierarchyFilterCategory.All).AddTo(Disposables);
        IsFilterAll = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        IsFilterEnvironment = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsFilterProps = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsFilterNetwork = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedSortModeIndex = new BindableReactiveProperty<int>((int)SceneHierarchySortMode.Default).AddTo(Disposables);
        SelectedItem = new BindableReactiveProperty<SceneItemEntry?>(null).AddTo(Disposables);
        HasOpenProject = new BindableReactiveProperty<bool>(workspace.CurrentProject.Value is not null).AddTo(Disposables);

        SelectFilterAllCommand = new ReactiveCommand<Unit>(_ => SetFilterCategory(SceneHierarchyFilterCategory.All)).AddTo(Disposables);
        SelectFilterEnvironmentCommand = new ReactiveCommand<Unit>(_ => SetFilterCategory(SceneHierarchyFilterCategory.Environment)).AddTo(Disposables);
        SelectFilterPropsCommand = new ReactiveCommand<Unit>(_ => SetFilterCategory(SceneHierarchyFilterCategory.Props)).AddTo(Disposables);
        SelectFilterNetworkCommand = new ReactiveCommand<Unit>(_ => SetFilterCategory(SceneHierarchyFilterCategory.Network)).AddTo(Disposables);
        AddNewPropCommand = new ReactiveCommand<Unit>(_ => Workspace.StartPlacementMode(EditorToolMode.PlaceProp)).AddTo(Disposables);
        AddNewBackgroundCommand = new ReactiveCommand<Unit>(_ => CreateBackground()).AddTo(Disposables);
        AddNewSplineCommand = new ReactiveCommand<Unit>(_ => Workspace.StartPlacementMode(EditorToolMode.PlaceSpline)).AddTo(Disposables);
        AddNewJunctionCommand = new ReactiveCommand<Unit>(_ => Workspace.StartPlacementMode(EditorToolMode.PlaceJunction)).AddTo(Disposables);

        FilterText.Subscribe(_ => ApplyFilter()).AddTo(Disposables);
        SelectedFilterCategory.Skip(1).Subscribe(cat =>
        {
            SyncFilterToggleStates(cat);
            ApplyFilter();
        }).AddTo(Disposables);
        SelectedSortModeIndex.Skip(1).Subscribe(_ => ApplyFilter()).AddTo(Disposables);
        SelectedItem.Skip(1).Subscribe(entry => OnSelectedItemChanged(entry)).AddTo(Disposables);
        Workspace.SelectedPropId.Subscribe(_ => SyncSelectionFromWorkspace()).AddTo(Disposables);
        Workspace.SelectedSplineId.Subscribe(_ => SyncSelectionFromWorkspace()).AddTo(Disposables);
        Workspace.SelectedJunctionId.Subscribe(_ => SyncSelectionFromWorkspace()).AddTo(Disposables);
        Workspace.SelectedBackgroundModelIndex.Subscribe(_ => SyncSelectionFromWorkspace()).AddTo(Disposables);
        Workspace.ProjectRevision.Subscribe(_ =>
        {
            HasOpenProject.Value = Workspace.CurrentProject.Value is not null;
            Rebuild();
        }).AddTo(Disposables);
        Rebuild();
    }

    public void SetFilterCategory(SceneHierarchyFilterCategory category)
    {
        if (SelectedFilterCategory.Value != category)
        {
            SelectedFilterCategory.Value = category;
        }
        else
        {
            SyncFilterToggleStates(category);
        }
    }

    public void SetSortMode(SceneHierarchySortMode sortMode)
    {
        SelectedSortModeIndex.Value = (int)sortMode;
    }

    private void SyncFilterToggleStates(SceneHierarchyFilterCategory category)
    {
        IsFilterAll.Value = category == SceneHierarchyFilterCategory.All;
        IsFilterEnvironment.Value = category == SceneHierarchyFilterCategory.Environment;
        IsFilterProps.Value = category == SceneHierarchyFilterCategory.Props;
        IsFilterNetwork.Value = category == SceneHierarchyFilterCategory.Network;
    }

    private void CreateBackground()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        SceneElementCreationHelper.CollectCatalogKeys(project, out List<string> modelKeys, out _, out _);
        SceneElementCreationHelper.PlaceDefaultBackground(Workspace, modelKeys, allowPlaceholderFallback: true);
    }

    public void FocusSelected()
    {
        SceneItemEntry? entry = SelectedItem.Value;
        if (entry is not null)
        {
            if (!string.IsNullOrEmpty(entry.PropId))
            {
                Workspace.SelectProp(entry.PropId);
            }
            else if (!string.IsNullOrEmpty(entry.SplineId))
            {
                Workspace.SelectSpline(entry.SplineId);
            }
            else if (!string.IsNullOrEmpty(entry.JunctionId))
            {
                Workspace.SelectJunction(entry.JunctionId);
            }
        }

        Workspace.RequestFocusSelectedOrDefault();
    }

    private void OnSelectedItemChanged(SceneItemEntry? entry)
    {
        if (IsSyncingSelection)
        {
            return;
        }

        IsSyncingSelection = true;
        try
        {
            if (entry is not null)
            {
                if (!string.IsNullOrEmpty(entry.PropId))
                {
                    Workspace.SelectProp(entry.PropId);
                }
                else if (!string.IsNullOrEmpty(entry.SplineId))
                {
                    Workspace.SelectSpline(entry.SplineId);
                }
                else if (!string.IsNullOrEmpty(entry.JunctionId))
                {
                    Workspace.SelectJunction(entry.JunctionId);
                }
                else if (0 <= entry.BackgroundIndex)
                {
                    Workspace.SelectBackgroundModel(entry.BackgroundIndex);
                }
            }
        }
        finally
        {
            IsSyncingSelection = false;
        }
    }

    private void SyncSelectionFromWorkspace()
    {
        if (IsSyncingSelection)
        {
            return;
        }

        IsSyncingSelection = true;
        try
        {
            string? propId = Workspace.SelectedPropId.Value;
            if (!string.IsNullOrEmpty(propId))
            {
                SelectedItem.Value = Items.FirstOrDefault(i => string.Equals(i.PropId, propId, StringComparison.Ordinal));
                return;
            }

            string? splineId = Workspace.SelectedSplineId.Value;
            if (!string.IsNullOrEmpty(splineId))
            {
                SelectedItem.Value = Items.FirstOrDefault(i => string.Equals(i.SplineId, splineId, StringComparison.Ordinal));
                return;
            }

            string? junctionId = Workspace.SelectedJunctionId.Value;
            if (!string.IsNullOrEmpty(junctionId))
            {
                SelectedItem.Value = Items.FirstOrDefault(i => string.Equals(i.JunctionId, junctionId, StringComparison.Ordinal));
                return;
            }

            int bgIndex = Workspace.SelectedBackgroundModelIndex.Value;
            if (0 <= bgIndex)
            {
                SelectedItem.Value = Items.FirstOrDefault(i => i.BackgroundIndex == bgIndex);
                return;
            }

            SelectedItem.Value = null;
        }
        finally
        {
            IsSyncingSelection = false;
        }
    }

    private void Rebuild()
    {
        AllEntries.Clear();
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            ApplyFilter();
            return;
        }

        WorldPlacementDocument p = project.Placement;
        int defaultOrder = 0;
        AllEntries.Add(new SceneItemEntry(
            "カメラ",
            "初期カメラ",
            $"チャンク({p.Camera.Pose.Chunk.X},{p.Camera.Pose.Chunk.Z}) ({p.Camera.Pose.LocalPose.X:0.#}, {p.Camera.Pose.LocalPose.Y:0.#}, {p.Camera.Pose.LocalPose.Z:0.#})",
            FilterCategory: SceneHierarchyFilterCategory.Environment,
            DefaultOrder: defaultOrder++));

        if (p.Avatar is not null)
        {
            AllEntries.Add(new SceneItemEntry(
                "アバター",
                "アバター",
                p.Avatar.XmlPath,
                FilterCategory: SceneHierarchyFilterCategory.Environment,
                DefaultOrder: defaultOrder++));
        }

        if (!string.IsNullOrEmpty(p.EnvironmentPath))
        {
            AllEntries.Add(new SceneItemEntry(
                "環境",
                "環境設定",
                p.EnvironmentPath,
                FilterCategory: SceneHierarchyFilterCategory.Environment,
                DefaultOrder: defaultOrder++));
        }

        for (int i = 0; i < p.BackgroundModels.Count; i++)
        {
            string bgKey = p.BackgroundModels[i];
            AllEntries.Add(new SceneItemEntry(
                "背景",
                bgKey,
                $"背景 #{i}",
                BackgroundIndex: i,
                FilterCategory: SceneHierarchyFilterCategory.Environment,
                DefaultOrder: defaultOrder++));
        }

        foreach (ChunkPropPlacement prop in p.Props)
        {
            string? propDisplayName = string.IsNullOrWhiteSpace(prop.DisplayName) ? null : prop.DisplayName;
            string propLabel = propDisplayName ?? prop.ModelKey;
            string propModelPrefix = propDisplayName is null ? string.Empty : $"{prop.ModelKey} | ";
            AllEntries.Add(new SceneItemEntry(
                "プロップ",
                propLabel,
                $"{propModelPrefix}チャンク({prop.Chunk.X},{prop.Chunk.Z}) ({prop.Pose.X:0.#}, {prop.Pose.Y:0.#}, {prop.Pose.Z:0.#}) [{prop.Id}]",
                PropId: prop.Id,
                FilterCategory: SceneHierarchyFilterCategory.Props,
                HasChunkCoordinate: true,
                ChunkX: prop.Chunk.X,
                ChunkZ: prop.Chunk.Z,
                DefaultOrder: defaultOrder++));
        }

        Dictionary<string, SplinePlacementNode> splineById = new(StringComparer.Ordinal);
        foreach (SplinePlacementNode spline in p.Splines)
        {
            splineById[spline.Id] = spline;
        }

        Dictionary<string, JunctionPlacementNode> junctionById = new(StringComparer.Ordinal);
        foreach (JunctionPlacementNode junction in p.Junctions)
        {
            junctionById[junction.Id] = junction;
        }

        NetworkTopologicalSortResult sort = NetworkTopologicalSorter.Sort(p);
        List<NetworkNodeRef> orderedNetwork = new(sort.OrderedNodes);
        HashSet<string> emittedIds = new(StringComparer.Ordinal);
        foreach (NetworkNodeRef nodeRef in orderedNetwork)
        {
            emittedIds.Add(nodeRef.Id);
        }

        foreach (SplinePlacementNode s in p.Splines)
        {
            if (emittedIds.Add(s.Id))
            {
                orderedNetwork.Add(new NetworkNodeRef(false, s.Id));
            }
        }

        foreach (JunctionPlacementNode j in p.Junctions)
        {
            if (emittedIds.Add(j.Id))
            {
                orderedNetwork.Add(new NetworkNodeRef(true, j.Id));
            }
        }

        foreach (NetworkNodeRef nodeRef in orderedNetwork)
        {
            if (!nodeRef.IsJunction && splineById.TryGetValue(nodeRef.Id, out SplinePlacementNode? spline))
            {
                double len = SplineAnchorUtilities.ComputeCurveTotalLength(spline);
                string originText = spline.Origin.Kind switch
                {
                    SplineOriginKind.ChunkPose => $"チャンク({spline.Origin.Chunk.X},{spline.Origin.Chunk.Z})",
                    SplineOriginKind.FromSplineOutlet => $"延長元({spline.Origin.SourceNodeId})",
                    SplineOriginKind.FromJunctionPort => $"延長元({spline.Origin.SourceNodeId}.{spline.Origin.SourcePortKey})",
                    _ => spline.Origin.Kind.ToString(),
                };
                string connText = spline.ConnectBezier is null
                    ? string.Empty
                    : $" -> 補間・接続({spline.ConnectBezier.TargetPort.ElementId})";
                string splineKey = string.IsNullOrEmpty(spline.Key) ? spline.Id : spline.Key;
                string? splineDisplayName = Workspace.GetElementDisplayName(spline.Id);
                (bool hasChunk, ChunkIndexModel chunk) = TryResolveSplineChunk(spline, splineById, junctionById);
                AllEntries.Add(new SceneItemEntry(
                    "スプライン",
                    string.IsNullOrEmpty(splineDisplayName) ? splineKey : splineDisplayName,
                    $"キー:{splineKey} | テンプレート:{spline.TemplateKey ?? "(なし)"} | {originText} | L={len:0.#}m{connText}",
                    SplineId: spline.Id,
                    FilterCategory: SceneHierarchyFilterCategory.Network,
                    HasChunkCoordinate: hasChunk,
                    ChunkX: chunk.X,
                    ChunkZ: chunk.Z,
                    DefaultOrder: defaultOrder++));
            }
            else if (nodeRef.IsJunction && junctionById.TryGetValue(nodeRef.Id, out JunctionPlacementNode? junction))
            {
                string originText = junction.Origin.Kind switch
                {
                    JunctionOriginKind.ChunkPose => $"チャンク({junction.Origin.Chunk.X},{junction.Origin.Chunk.Z})",
                    JunctionOriginKind.FromSplineOutlet => $"延長元({junction.Origin.SourceNodeId}->{junction.Origin.TargetPortKey})",
                    JunctionOriginKind.FromJunctionPort => $"延長元({junction.Origin.SourceNodeId}.{junction.Origin.SourcePortKey}->{junction.Origin.TargetPortKey})",
                    _ => junction.Origin.Kind.ToString(),
                };
                string junctionKey = string.IsNullOrEmpty(junction.Key) ? junction.Id : junction.Key;
                string? junctionDisplayName = Workspace.GetElementDisplayName(junction.Id);
                (bool hasChunk, ChunkIndexModel chunk) = TryResolveJunctionChunk(junction, splineById, junctionById);
                AllEntries.Add(new SceneItemEntry(
                    "ジャンクション",
                    string.IsNullOrEmpty(junctionDisplayName) ? junctionKey : junctionDisplayName,
                    $"キー:{junctionKey} | テンプレート:{junction.TemplateKey} | {originText}",
                    JunctionId: junction.Id,
                    FilterCategory: SceneHierarchyFilterCategory.Network,
                    HasChunkCoordinate: hasChunk,
                    ChunkX: chunk.X,
                    ChunkZ: chunk.Z,
                    DefaultOrder: defaultOrder++));
            }
        }

        ApplyFilter();
    }

    private static (bool HasChunk, ChunkIndexModel Chunk) TryResolveSplineChunk(
        SplinePlacementNode spline,
        IReadOnlyDictionary<string, SplinePlacementNode> splineById,
        IReadOnlyDictionary<string, JunctionPlacementNode> junctionById)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        return TryResolveNodeChunk(isJunction: false, spline.Id, splineById, junctionById, visited);
    }

    private static (bool HasChunk, ChunkIndexModel Chunk) TryResolveJunctionChunk(
        JunctionPlacementNode junction,
        IReadOnlyDictionary<string, SplinePlacementNode> splineById,
        IReadOnlyDictionary<string, JunctionPlacementNode> junctionById)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        return TryResolveNodeChunk(isJunction: true, junction.Id, splineById, junctionById, visited);
    }

    private static (bool HasChunk, ChunkIndexModel Chunk) TryResolveNodeChunk(
        bool isJunction,
        string nodeId,
        IReadOnlyDictionary<string, SplinePlacementNode> splineById,
        IReadOnlyDictionary<string, JunctionPlacementNode> junctionById,
        HashSet<string> visited)
    {
        string visitKey = $"{(isJunction ? 'J' : 'S')}:{nodeId}";
        if (string.IsNullOrEmpty(nodeId) || !visited.Add(visitKey))
        {
            return (false, ChunkIndexModel.Zero);
        }

        if (!isJunction && splineById.TryGetValue(nodeId, out SplinePlacementNode? spline))
        {
            if (spline.Origin.Kind == SplineOriginKind.ChunkPose)
            {
                return (true, spline.Origin.Chunk);
            }

            if (!string.IsNullOrEmpty(spline.Origin.SourceNodeId))
            {
                return TryResolveNodeChunk(
                    spline.Origin.Kind == SplineOriginKind.FromJunctionPort,
                    spline.Origin.SourceNodeId,
                    splineById,
                    junctionById,
                    visited);
            }

            return (false, ChunkIndexModel.Zero);
        }

        if (isJunction && junctionById.TryGetValue(nodeId, out JunctionPlacementNode? junction))
        {
            if (junction.Origin.Kind == JunctionOriginKind.ChunkPose)
            {
                return (true, junction.Origin.Chunk);
            }

            if (!string.IsNullOrEmpty(junction.Origin.SourceNodeId))
            {
                return TryResolveNodeChunk(
                    junction.Origin.Kind == JunctionOriginKind.FromJunctionPort,
                    junction.Origin.SourceNodeId,
                    splineById,
                    junctionById,
                    visited);
            }
        }

        return (false, ChunkIndexModel.Zero);
    }

    private void ApplyFilter()
    {
        string filter = FilterText.Value.Trim();
        SceneHierarchyFilterCategory categoryFilter = SelectedFilterCategory.Value;
        SceneHierarchySortMode sortMode = Enum.IsDefined(typeof(SceneHierarchySortMode), SelectedSortModeIndex.Value)
            ? (SceneHierarchySortMode)SelectedSortModeIndex.Value
            : SceneHierarchySortMode.Default;

        List<SceneItemEntry> filtered = new(AllEntries.Count);
        foreach (SceneItemEntry entry in AllEntries)
        {
            if (categoryFilter != SceneHierarchyFilterCategory.All && entry.FilterCategory != categoryFilter)
            {
                continue;
            }

            if (string.IsNullOrEmpty(filter)
                || entry.Label.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || entry.Category.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || entry.SubLabel.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(entry);
            }
        }

        if (sortMode == SceneHierarchySortMode.Name)
        {
            filtered.Sort(static (a, b) =>
            {
                int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Label, b.Label);
                return cmp != 0 ? cmp : a.DefaultOrder.CompareTo(b.DefaultOrder);
            });
        }
        else if (sortMode == SceneHierarchySortMode.Chunk)
        {
            filtered.Sort(static (a, b) =>
            {
                int hasChunkCmp = (a.HasChunkCoordinate ? 1 : 0).CompareTo(b.HasChunkCoordinate ? 1 : 0);
                if (hasChunkCmp != 0)
                {
                    return hasChunkCmp;
                }

                if (a.HasChunkCoordinate)
                {
                    int xCmp = a.ChunkX.CompareTo(b.ChunkX);
                    if (xCmp != 0)
                    {
                        return xCmp;
                    }

                    int zCmp = a.ChunkZ.CompareTo(b.ChunkZ);
                    if (zCmp != 0)
                    {
                        return zCmp;
                    }
                }

                return a.DefaultOrder.CompareTo(b.DefaultOrder);
            });
        }

        Items.Clear();
        foreach (SceneItemEntry entry in filtered)
        {
            Items.Add(entry);
        }

        SyncSelectionFromWorkspace();
    }

    public void Dispose()
    {
        Disposables.Dispose();
    }
}
