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
/// Row item displayed in inspector list boxes for junction static props, curve extrusion overrides, and explicit port connections.
/// </summary>
public sealed record InspectorListEntry(
    int Index,
    string DisplayLabel);

/// <summary>
/// Tool ViewModel displaying context-sensitive selected 3D Prop, BackgroundModel, Spline, and Junction properties
/// alongside explicit network connections and workspace dirty/protected file overview.
/// </summary>
public sealed partial class InspectorToolViewModel : Tool, IDisposable
{
    private readonly WorldWorkspaceService Workspace;
    private readonly CompositeDisposable Disposables = new();
    private bool IsSyncingProp;
    private bool IsSyncingSpline;
    private bool IsSyncingBackground;
    private bool IsSyncingJunction;
    private bool IsCommittingProp;
    private bool IsCommittingBackground;
    private bool IsCommittingSpline;
    private bool IsCommittingJunction;

    public BindableReactiveProperty<bool> HasAnySelection { get; }
    public BindableReactiveProperty<bool> HasSelectedProp { get; }
    public BindableReactiveProperty<string> PropTitleText { get; }
    public BindableReactiveProperty<string> PropDisplayName { get; }
    public BindableReactiveProperty<string> SelectedPropIdText { get; }
    public ObservableCollection<string> AvailableModelKeys { get; } = new();
    public BindableReactiveProperty<string> SelectedPropModelKey { get; }

    public BindableReactiveProperty<decimal?> PropChunkX { get; }
    public BindableReactiveProperty<decimal?> PropChunkZ { get; }
    public BindableReactiveProperty<decimal?> PropLocalX { get; }
    public BindableReactiveProperty<decimal?> PropLocalY { get; }
    public BindableReactiveProperty<decimal?> PropLocalZ { get; }
    public BindableReactiveProperty<decimal?> PropRotX { get; }
    public BindableReactiveProperty<decimal?> PropRotY { get; }
    public BindableReactiveProperty<decimal?> PropRotZ { get; }

    // Selected BackgroundModel Inspector
    public BindableReactiveProperty<bool> HasSelectedBackground { get; }
    public BindableReactiveProperty<string> SelectedBackgroundIndexText { get; }
    public BindableReactiveProperty<string> SelectedBackgroundModelKey { get; }

    // Selected Spline Inspector
    public BindableReactiveProperty<bool> HasSelectedSpline { get; }
    public BindableReactiveProperty<string> SplineTitleText { get; }
    public BindableReactiveProperty<string> SplineDisplayName { get; }
    public BindableReactiveProperty<string> SplineOriginSummaryText { get; }
    public BindableReactiveProperty<bool> IsSplineChunkPoseOrigin { get; }
    public BindableReactiveProperty<string> SplineKey { get; }
    public ObservableCollection<string> AvailableSplineTemplateKeys { get; } = new();
    public BindableReactiveProperty<string> SplineTemplateKey { get; }
    public BindableReactiveProperty<decimal?> SplineChunkX { get; }
    public BindableReactiveProperty<decimal?> SplineChunkZ { get; }
    public BindableReactiveProperty<decimal?> SplineLocalX { get; }
    public BindableReactiveProperty<decimal?> SplineLocalY { get; }
    public BindableReactiveProperty<decimal?> SplineLocalZ { get; }
    public BindableReactiveProperty<decimal?> SplineRotX { get; }
    public BindableReactiveProperty<decimal?> SplineRotY { get; }
    public BindableReactiveProperty<decimal?> SplineRotZ { get; }
    public BindableReactiveProperty<string> SplinePreBuildUserCode { get; }

    // Spline Outlet -> IntoJunction chaining
    public ObservableCollection<string> AvailableJunctionTemplateKeys { get; } = new();
    public BindableReactiveProperty<string> SelectedChainJunctionTemplateKey { get; }
    public ObservableCollection<string> CompatibleChainJunctionPorts { get; } = new();
    public BindableReactiveProperty<string> SelectedChainJunctionPortKey { get; }
    public BindableReactiveProperty<bool> CanExtendJunctionFromSplineOutlet { get; }

    // ConnectBezier Controls
    public ObservableCollection<CompatiblePortCandidate> CompatibleConnectTargets { get; } = new();
    public BindableReactiveProperty<bool> HasCompatibleConnectTargets { get; }
    public BindableReactiveProperty<CompatiblePortCandidate?> SelectedConnectTarget { get; }
    public BindableReactiveProperty<decimal?> ConnectHandleScale { get; }
    public BindableReactiveProperty<string> ConnectOutputAnchorId { get; }
    public BindableReactiveProperty<string> ConnectStatusText { get; }
    public BindableReactiveProperty<bool> HasActiveConnectBezier { get; }

    // Selected Junction Inspector
    public BindableReactiveProperty<bool> HasSelectedJunction { get; }
    public BindableReactiveProperty<string> JunctionTitleText { get; }
    public BindableReactiveProperty<string> JunctionDisplayName { get; }
    public BindableReactiveProperty<string> JunctionKey { get; }
    public BindableReactiveProperty<string> JunctionTemplateKey { get; }
    public BindableReactiveProperty<string> JunctionOriginSummaryText { get; }
    public BindableReactiveProperty<bool> IsJunctionChunkPoseOrigin { get; }
    public BindableReactiveProperty<decimal?> JunctionChunkX { get; }
    public BindableReactiveProperty<decimal?> JunctionChunkZ { get; }
    public BindableReactiveProperty<decimal?> JunctionLocalX { get; }
    public BindableReactiveProperty<decimal?> JunctionLocalY { get; }
    public BindableReactiveProperty<decimal?> JunctionLocalZ { get; }
    public BindableReactiveProperty<decimal?> JunctionRotX { get; }
    public BindableReactiveProperty<decimal?> JunctionRotY { get; }
    public BindableReactiveProperty<decimal?> JunctionRotZ { get; }
    public BindableReactiveProperty<string> JunctionPreBuildUserCode { get; }

    // Junction Port Chaining & Explicit Network.Connect
    public ObservableCollection<string> AvailableJunctionPortKeys { get; } = new();
    public BindableReactiveProperty<string> SelectedJunctionPortKey { get; }
    public ObservableCollection<string> CompatibleSplineTemplatesForJunctionPort { get; } = new();
    public BindableReactiveProperty<string> SelectedChainSplineTemplateKey { get; }
    public BindableReactiveProperty<bool> CanExtendSplineFromJunctionPort { get; }
    public BindableReactiveProperty<string> SelectedJunctionChainTargetTemplateKey { get; }
    public ObservableCollection<string> CompatibleJunctionPortsForJunctionChain { get; } = new();
    public BindableReactiveProperty<string> SelectedJunctionChainTargetPortKey { get; }
    public BindableReactiveProperty<bool> CanExtendJunctionFromJunctionPort { get; }
    public ObservableCollection<CompatiblePortCandidate> CompatibleExplicitConnectTargets { get; } = new();
    public BindableReactiveProperty<CompatiblePortCandidate?> SelectedExplicitConnectTarget { get; }
    public BindableReactiveProperty<bool> HasCompatibleExplicitConnectTargets { get; }
    public BindableReactiveProperty<string> SelectedJunctionPortStatusText { get; }
    public BindableReactiveProperty<bool> HasActiveExplicitConnectionOnSelectedPort { get; }
    public BindableReactiveProperty<bool> IsSelectedJunctionPortFree { get; }
    public BindableReactiveProperty<bool> IsJunctionExtendSplineMode { get; }
    public BindableReactiveProperty<bool> IsJunctionChainJunctionMode { get; }
    public BindableReactiveProperty<bool> IsJunctionExplicitConnectMode { get; }
    public BindableReactiveProperty<bool> IsPickingSplineConnectTargetIn3D { get; }
    public BindableReactiveProperty<bool> IsPickingJunctionConnectTargetIn3D { get; }

    // PathOverrides (TrafficDensityFactor)
    public ObservableCollection<string> JunctionPathKeys { get; } = new();
    public BindableReactiveProperty<string> SelectedJunctionPathKey { get; }
    public BindableReactiveProperty<decimal?> JunctionPathTrafficDensity { get; }
    public BindableReactiveProperty<string> JunctionPathOverrideStatusText { get; }

    // CurveOverrides (AddCurve PutExtrusion)
    public ObservableCollection<string> JunctionCurveKeys { get; } = new();
    public BindableReactiveProperty<string> SelectedJunctionCurveKey { get; }
    public ObservableCollection<InspectorListEntry> JunctionCurveExtrusions { get; } = new();
    public BindableReactiveProperty<int> SelectedJunctionCurveExtrusionIndex { get; }
    public ObservableCollection<string> AvailableCrossSectionKeys { get; } = new();
    public BindableReactiveProperty<string> NewCurveExtrusionSectionKey { get; }
    public BindableReactiveProperty<decimal?> NewCurveExtrusionFrom { get; }
    public BindableReactiveProperty<decimal?> NewCurveExtrusionTo { get; }

    // Static Instance Props
    public ObservableCollection<InspectorListEntry> JunctionStaticProps { get; } = new();
    public BindableReactiveProperty<int> SelectedJunctionStaticPropIndex { get; }
    public BindableReactiveProperty<string> NewJunctionStaticPropModelKey { get; }
    public BindableReactiveProperty<decimal?> NewJunctionStaticPropX { get; }
    public BindableReactiveProperty<decimal?> NewJunctionStaticPropY { get; }
    public BindableReactiveProperty<decimal?> NewJunctionStaticPropZ { get; }

    // Explicit Port Connections (Network.Connect)
    public ObservableCollection<InspectorListEntry> ExplicitConnections { get; } = new();
    public BindableReactiveProperty<int> SelectedExplicitConnectionIndex { get; }
    public BindableReactiveProperty<bool> HasExplicitConnections { get; }

    public ReactiveCommand<Unit> FocusSelectedPropCommand { get; }
    public ReactiveCommand<Unit> DeleteSelectedPropCommand { get; }
    public ReactiveCommand<Unit> AddNewPropCommand { get; }
    public ReactiveCommand<Unit> AddNewBackgroundCommand { get; }
    public ReactiveCommand<Unit> DeleteSelectedBackgroundCommand { get; }
    public ReactiveCommand<Unit> MoveBackgroundUpCommand { get; }
    public ReactiveCommand<Unit> MoveBackgroundDownCommand { get; }

    public ReactiveCommand<Unit> AddNewSplineCommand { get; }
    public ReactiveCommand<Unit> FocusSelectedSplineCommand { get; }
    public ReactiveCommand<Unit> DeleteSelectedSplineCommand { get; }
    public ReactiveCommand<Unit> ExtendSplineFromOutletCommand { get; }
    public ReactiveCommand<Unit> ExtendJunctionFromSplineOutletCommand { get; }
    public ReactiveCommand<Unit> ClearSplineTemplateCommand { get; }
    public ReactiveCommand<Unit> ApplyConnectBezierCommand { get; }
    public ReactiveCommand<Unit> ClearConnectBezierCommand { get; }
    public ReactiveCommand<Unit> ToggleSplineConnectPickIn3DCommand { get; }

    public ReactiveCommand<Unit> AddNewJunctionCommand { get; }
    public ReactiveCommand<Unit> FocusSelectedJunctionCommand { get; }
    public ReactiveCommand<Unit> DeleteSelectedJunctionCommand { get; }
    public ReactiveCommand<Unit> SelectJunctionExtendSplineModeCommand { get; }
    public ReactiveCommand<Unit> SelectJunctionChainJunctionModeCommand { get; }
    public ReactiveCommand<Unit> SelectJunctionExplicitConnectModeCommand { get; }
    public ReactiveCommand<Unit> ExtendSplineFromJunctionPortCommand { get; }
    public ReactiveCommand<Unit> ExtendJunctionFromJunctionPortCommand { get; }
    public ReactiveCommand<Unit> AddExplicitPortConnectionCommand { get; }
    public ReactiveCommand<Unit> DisconnectSelectedJunctionPortCommand { get; }
    public ReactiveCommand<Unit> ToggleJunctionConnectPickIn3DCommand { get; }
    public ReactiveCommand<Unit> RemoveExplicitPortConnectionCommand { get; }
    public ReactiveCommand<Unit> ApplyJunctionPathOverrideCommand { get; }
    public ReactiveCommand<Unit> RemoveJunctionPathOverrideCommand { get; }
    public ReactiveCommand<Unit> AddJunctionCurveExtrusionCommand { get; }
    public ReactiveCommand<Unit> RemoveJunctionCurveExtrusionCommand { get; }
    public ReactiveCommand<Unit> AddJunctionStaticPropCommand { get; }
    public ReactiveCommand<Unit> RemoveJunctionStaticPropCommand { get; }

    public BindableReactiveProperty<string> SummaryText { get; }
    public ObservableCollection<string> DirtyFilesList { get; } = new();
    public ObservableCollection<string> ProtectedFilesList { get; } = new();

    public InspectorToolViewModel(WorldWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;

        HasAnySelection = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        HasSelectedProp = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PropTitleText = new BindableReactiveProperty<string>("3D プロップ").AddTo(Disposables);
        PropDisplayName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedPropIdText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedPropModelKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        PropChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropLocalX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropLocalY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropLocalZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        HasSelectedBackground = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedBackgroundIndexText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedBackgroundModelKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        HasSelectedSpline = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SplineTitleText = new BindableReactiveProperty<string>("スプライン").AddTo(Disposables);
        SplineDisplayName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SplineOriginSummaryText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        IsSplineChunkPoseOrigin = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SplineKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SplineTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SplineChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineLocalX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineLocalY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineLocalZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplineRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SplinePreBuildUserCode = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        SelectedChainJunctionTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedChainJunctionPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CanExtendJunctionFromSplineOutlet = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        HasCompatibleConnectTargets = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedConnectTarget = new BindableReactiveProperty<CompatiblePortCandidate?>(null).AddTo(Disposables);
        ConnectHandleScale = new BindableReactiveProperty<decimal?>(0.5m).AddTo(Disposables);
        ConnectOutputAnchorId = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        ConnectStatusText = new BindableReactiveProperty<string>("未接続").AddTo(Disposables);
        HasActiveConnectBezier = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        HasSelectedJunction = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        JunctionTitleText = new BindableReactiveProperty<string>("ジャンクション").AddTo(Disposables);
        JunctionDisplayName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        JunctionKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        JunctionTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        JunctionOriginSummaryText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        IsJunctionChunkPoseOrigin = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        JunctionChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionLocalX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionLocalY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionLocalZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JunctionPreBuildUserCode = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        SelectedJunctionPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedChainSplineTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CanExtendSplineFromJunctionPort = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedJunctionChainTargetTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedJunctionChainTargetPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CanExtendJunctionFromJunctionPort = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedExplicitConnectTarget = new BindableReactiveProperty<CompatiblePortCandidate?>(null).AddTo(Disposables);
        HasCompatibleExplicitConnectTargets = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SelectedJunctionPortStatusText = new BindableReactiveProperty<string>("状態: 未選択").AddTo(Disposables);
        HasActiveExplicitConnectionOnSelectedPort = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsSelectedJunctionPortFree = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsJunctionExtendSplineMode = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        IsJunctionChainJunctionMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsJunctionExplicitConnectMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsPickingSplineConnectTargetIn3D = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsPickingJunctionConnectTargetIn3D = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        SelectedJunctionPathKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        JunctionPathTrafficDensity = new BindableReactiveProperty<decimal?>(1.0m).AddTo(Disposables);
        JunctionPathOverrideStatusText = new BindableReactiveProperty<string>("未設定 (テンプレート既定値)").AddTo(Disposables);

        SelectedJunctionCurveKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        SelectedJunctionCurveExtrusionIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        NewCurveExtrusionSectionKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        NewCurveExtrusionFrom = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        NewCurveExtrusionTo = new BindableReactiveProperty<decimal?>(5m).AddTo(Disposables);

        SelectedJunctionStaticPropIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        NewJunctionStaticPropModelKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        NewJunctionStaticPropX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        NewJunctionStaticPropY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        NewJunctionStaticPropZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        SelectedExplicitConnectionIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        HasExplicitConnections = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        SummaryText = new BindableReactiveProperty<string>("ワールド未読込").AddTo(Disposables);

        FocusSelectedPropCommand = new ReactiveCommand<Unit>(u => Workspace.RequestFocusSelectedOrDefault()).AddTo(Disposables);
        DeleteSelectedPropCommand = new ReactiveCommand<Unit>(u =>
        {
            string? id = Workspace.SelectedPropId.Value;
            if (!string.IsNullOrEmpty(id))
            {
                Workspace.RemovePropPlacement(id);
            }
        }).AddTo(Disposables);

        AddNewPropCommand = new ReactiveCommand<Unit>(u => AddNewDefaultProp()).AddTo(Disposables);
        AddNewBackgroundCommand = new ReactiveCommand<Unit>(u => AddNewDefaultBackground()).AddTo(Disposables);
        DeleteSelectedBackgroundCommand = new ReactiveCommand<Unit>(u =>
        {
            int bgIdx = Workspace.SelectedBackgroundModelIndex.Value;
            if (0 <= bgIdx)
            {
                Workspace.RemoveBackgroundModelAt(bgIdx);
            }
        }).AddTo(Disposables);
        MoveBackgroundUpCommand = new ReactiveCommand<Unit>(u =>
        {
            int bgIdx = Workspace.SelectedBackgroundModelIndex.Value;
            if (0 < bgIdx)
            {
                Workspace.MoveBackgroundModel(bgIdx, bgIdx - 1);
            }
        }).AddTo(Disposables);
        MoveBackgroundDownCommand = new ReactiveCommand<Unit>(u =>
        {
            int bgIdx = Workspace.SelectedBackgroundModelIndex.Value;
            if (0 <= bgIdx)
            {
                Workspace.MoveBackgroundModel(bgIdx, bgIdx + 1);
            }
        }).AddTo(Disposables);

        AddNewSplineCommand = new ReactiveCommand<Unit>(u => AddNewDefaultSpline()).AddTo(Disposables);
        FocusSelectedSplineCommand = new ReactiveCommand<Unit>(u => Workspace.RequestFocusSelectedOrDefault()).AddTo(Disposables);
        DeleteSelectedSplineCommand = new ReactiveCommand<Unit>(u =>
        {
            string? id = Workspace.SelectedSplineId.Value;
            if (!string.IsNullOrEmpty(id))
            {
                Workspace.RemoveSplinePlacement(id);
            }
        }).AddTo(Disposables);
        ExtendSplineFromOutletCommand = new ReactiveCommand<Unit>(u =>
        {
            string? id = Workspace.SelectedSplineId.Value;
            if (!string.IsNullOrEmpty(id))
            {
                Workspace.AddChainedSplineFromOutlet(id);
            }
        }).AddTo(Disposables);
        ExtendJunctionFromSplineOutletCommand = new ReactiveCommand<Unit>(u => ExtendJunctionFromSelectedSplineOutlet()).AddTo(Disposables);
        ClearSplineTemplateCommand = new ReactiveCommand<Unit>(u => ClearSelectedSplineTemplate()).AddTo(Disposables);
        ApplyConnectBezierCommand = new ReactiveCommand<Unit>(u => ApplySelectedConnectBezier()).AddTo(Disposables);
        ClearConnectBezierCommand = new ReactiveCommand<Unit>(u => ClearSelectedConnectBezier()).AddTo(Disposables);
        ToggleSplineConnectPickIn3DCommand = new ReactiveCommand<Unit>(u => ToggleSplineConnectPickIn3D()).AddTo(Disposables);

        AddNewJunctionCommand = new ReactiveCommand<Unit>(u => AddNewDefaultJunction()).AddTo(Disposables);
        FocusSelectedJunctionCommand = new ReactiveCommand<Unit>(u => Workspace.RequestFocusSelectedOrDefault()).AddTo(Disposables);
        DeleteSelectedJunctionCommand = new ReactiveCommand<Unit>(u =>
        {
            string? id = Workspace.SelectedJunctionId.Value;
            if (!string.IsNullOrEmpty(id))
            {
                Workspace.RemoveJunctionPlacement(id);
            }
        }).AddTo(Disposables);
        SelectJunctionExtendSplineModeCommand = new ReactiveCommand<Unit>(u => SetJunctionConnectionMode(0)).AddTo(Disposables);
        SelectJunctionChainJunctionModeCommand = new ReactiveCommand<Unit>(u => SetJunctionConnectionMode(1)).AddTo(Disposables);
        SelectJunctionExplicitConnectModeCommand = new ReactiveCommand<Unit>(u => SetJunctionConnectionMode(2)).AddTo(Disposables);
        ExtendSplineFromJunctionPortCommand = new ReactiveCommand<Unit>(u => ExtendSplineFromSelectedJunctionPort()).AddTo(Disposables);
        ExtendJunctionFromJunctionPortCommand = new ReactiveCommand<Unit>(u => ExtendJunctionFromSelectedJunctionPort()).AddTo(Disposables);
        AddExplicitPortConnectionCommand = new ReactiveCommand<Unit>(u => AddExplicitPortConnectionFromSelectedJunction()).AddTo(Disposables);
        DisconnectSelectedJunctionPortCommand = new ReactiveCommand<Unit>(u => DisconnectExplicitConnectionOnSelectedJunctionPort()).AddTo(Disposables);
        ToggleJunctionConnectPickIn3DCommand = new ReactiveCommand<Unit>(u => ToggleJunctionConnectPickIn3D()).AddTo(Disposables);
        RemoveExplicitPortConnectionCommand = new ReactiveCommand<Unit>(u =>
        {
            int idx = SelectedExplicitConnectionIndex.Value;
            if (0 <= idx)
            {
                Workspace.RemoveExplicitPortConnection(idx);
            }
        }).AddTo(Disposables);
        ApplyJunctionPathOverrideCommand = new ReactiveCommand<Unit>(u => ApplySelectedJunctionPathOverride()).AddTo(Disposables);
        RemoveJunctionPathOverrideCommand = new ReactiveCommand<Unit>(u => RemoveSelectedJunctionPathOverride()).AddTo(Disposables);
        AddJunctionCurveExtrusionCommand = new ReactiveCommand<Unit>(u => AddSelectedJunctionCurveExtrusion()).AddTo(Disposables);
        RemoveJunctionCurveExtrusionCommand = new ReactiveCommand<Unit>(u => RemoveSelectedJunctionCurveExtrusion()).AddTo(Disposables);
        AddJunctionStaticPropCommand = new ReactiveCommand<Unit>(u => AddSelectedJunctionStaticProp()).AddTo(Disposables);
        RemoveJunctionStaticPropCommand = new ReactiveCommand<Unit>(u => RemoveSelectedJunctionStaticProp()).AddTo(Disposables);

        PropDisplayName.Skip(1).Subscribe(_ => { if (!IsSyncingProp) CommitPropDisplayName(); }).AddTo(Disposables);
        SelectedPropModelKey.Skip(1).Subscribe(_ => CommitSelectedPropModelKey()).AddTo(Disposables);
        SelectedBackgroundModelKey.Skip(1).Subscribe(_ => CommitSelectedBackgroundModelKey()).AddTo(Disposables);
        HookPoseCommit(PropChunkX);
        HookPoseCommit(PropChunkZ);
        HookPoseCommit(PropLocalX);
        HookPoseCommit(PropLocalY);
        HookPoseCommit(PropLocalZ);
        HookPoseCommit(PropRotX);
        HookPoseCommit(PropRotY);
        HookPoseCommit(PropRotZ);

        SplineDisplayName.Skip(1).Subscribe(_ => { if (!IsSyncingSpline) CommitSplineDisplayName(); }).AddTo(Disposables);
        SplineKey.Skip(1).Subscribe(_ => { if (!IsSyncingSpline) CommitSplineMetadata(); }).AddTo(Disposables);
        SplineTemplateKey.Skip(1).Subscribe(_ => { if (!IsSyncingSpline) CommitSplineMetadata(); }).AddTo(Disposables);
        SplinePreBuildUserCode.Skip(1).Subscribe(_ => { if (!IsSyncingSpline) CommitSplineMetadata($"Inspector.SplineCode"); }).AddTo(Disposables);
        SelectedChainJunctionTemplateKey.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingSpline)
            {
                RefreshSelectedSplineJunctionChainCandidates();
            }
        }).AddTo(Disposables);
        HookSplinePoseCommit(SplineChunkX);
        HookSplinePoseCommit(SplineChunkZ);
        HookSplinePoseCommit(SplineLocalX);
        HookSplinePoseCommit(SplineLocalY);
        HookSplinePoseCommit(SplineLocalZ);
        HookSplinePoseCommit(SplineRotX);
        HookSplinePoseCommit(SplineRotY);
        HookSplinePoseCommit(SplineRotZ);

        JunctionDisplayName.Skip(1).Subscribe(_ => { if (!IsSyncingJunction) CommitJunctionDisplayName(); }).AddTo(Disposables);
        JunctionKey.Skip(1).Subscribe(_ => { if (!IsSyncingJunction) CommitJunctionMetadata(); }).AddTo(Disposables);
        JunctionTemplateKey.Skip(1).Subscribe(_ => { if (!IsSyncingJunction) CommitJunctionMetadata(); }).AddTo(Disposables);
        JunctionPreBuildUserCode.Skip(1).Subscribe(_ => { if (!IsSyncingJunction) CommitJunctionMetadata("Inspector.JunctionCode"); }).AddTo(Disposables);
        HookJunctionPoseCommit(JunctionChunkX);
        HookJunctionPoseCommit(JunctionChunkZ);
        HookJunctionPoseCommit(JunctionLocalX);
        HookJunctionPoseCommit(JunctionLocalY);
        HookJunctionPoseCommit(JunctionLocalZ);
        HookJunctionPoseCommit(JunctionRotX);
        HookJunctionPoseCommit(JunctionRotY);
        HookJunctionPoseCommit(JunctionRotZ);

        SelectedJunctionPortKey.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingJunction)
            {
                RefreshSelectedJunctionPortTargets();
                SyncPortPickToggleStates();
            }
        }).AddTo(Disposables);
        SelectedJunctionChainTargetTemplateKey.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingJunction)
            {
                RefreshSelectedJunctionToJunctionTargets();
            }
        }).AddTo(Disposables);
        SelectedJunctionPathKey.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingJunction)
            {
                SyncSelectedJunctionPathOverride();
            }
        }).AddTo(Disposables);
        SelectedJunctionCurveKey.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingJunction)
            {
                SyncSelectedJunctionCurveOverride();
            }
        }).AddTo(Disposables);

        Workspace.SelectedPropId.Subscribe(_ => SyncSelectedPropFromModel()).AddTo(Disposables);
        Workspace.SelectedSplineId.Subscribe(_ =>
        {
            SyncSelectedSplineFromModel();
            SyncPortPickToggleStates();
        }).AddTo(Disposables);
        Workspace.SelectedJunctionId.Subscribe(_ =>
        {
            SyncSelectedJunctionFromModel();
            SyncPortPickToggleStates();
        }).AddTo(Disposables);
        Workspace.SelectedBackgroundModelIndex.Subscribe(_ => SyncSelectedBackgroundFromModel()).AddTo(Disposables);
        Workspace.ActiveToolMode.Subscribe(_ => SyncPortPickToggleStates()).AddTo(Disposables);
        Workspace.PendingConnectSourcePort.Subscribe(_ => SyncPortPickToggleStates()).AddTo(Disposables);
        Workspace.ProjectRevision.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Rebuild();
    }

    private void HookPoseCommit(BindableReactiveProperty<decimal?> prop)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingProp)
            {
                CommitSelectedPropPose();
            }
        }).AddTo(Disposables);
    }

    private void CommitSelectedPropModelKey()
    {
        if (IsSyncingProp)
        {
            return;
        }

        string? propId = Workspace.SelectedPropId.Value;
        string? modelKey = SelectedPropModelKey.Value;
        if (!string.IsNullOrEmpty(propId) && !string.IsNullOrWhiteSpace(modelKey))
        {
            IsCommittingProp = true;
            try
            {
                Workspace.SetPropModelKey(propId, modelKey.Trim());
            }
            finally
            {
                IsCommittingProp = false;
            }
        }
    }

    private void CommitSelectedPropPose()
    {
        if (IsSyncingProp)
        {
            return;
        }

        string? propId = Workspace.SelectedPropId.Value;
        if (string.IsNullOrEmpty(propId))
        {
            return;
        }

        ChunkIndexModel chunk = new ChunkIndexModel(
            (int)(PropChunkX.Value ?? 0m),
            (int)(PropChunkZ.Value ?? 0m));

        PoseDegreesModel localPose = new PoseDegreesModel(
            (double)(PropLocalX.Value ?? 0m),
            (double)(PropLocalY.Value ?? 0m),
            (double)(PropLocalZ.Value ?? 0m),
            (double)(PropRotX.Value ?? 0m),
            (double)(PropRotY.Value ?? 0m),
            (double)(PropRotZ.Value ?? 0m));

        WorldPoseDegreesModel normalized = new WorldPoseDegreesModel(chunk, localPose).Normalized();
        Workspace.SetPropPose(propId, normalized, $"Inspector.PropPose.{propId}");
    }

    private void AddNewDefaultProp()
    {
        SceneElementCreationHelper.PlaceDefaultProp(Workspace, 0, 0, AvailableModelKeys, allowPlaceholderFallback: true);
    }

    private void AddNewDefaultBackground()
    {
        SceneElementCreationHelper.PlaceDefaultBackground(Workspace, AvailableModelKeys, allowPlaceholderFallback: true);
    }

    private void CommitSelectedBackgroundModelKey()
    {
        if (IsSyncingBackground)
        {
            return;
        }

        int bgIdx = Workspace.SelectedBackgroundModelIndex.Value;
        string? modelKey = SelectedBackgroundModelKey.Value;
        if (0 <= bgIdx && !string.IsNullOrWhiteSpace(modelKey))
        {
            IsCommittingBackground = true;
            try
            {
                Workspace.SetBackgroundModelKey(bgIdx, modelKey.Trim());
            }
            finally
            {
                IsCommittingBackground = false;
            }
        }
    }

    private void Rebuild()
    {
        IsSyncingProp = true;
        IsSyncingSpline = true;
        IsSyncingBackground = true;
        IsSyncingJunction = true;
        try
        {
            DirtyFilesList.Clear();
            ProtectedFilesList.Clear();
            ExplicitConnections.Clear();
            HasExplicitConnections.Value = false;

            WorldProject? project = Workspace.CurrentProject.Value;
            if (project is null)
            {
                AvailableModelKeys.Clear();
                AvailableSplineTemplateKeys.Clear();
                AvailableJunctionTemplateKeys.Clear();
                AvailableCrossSectionKeys.Clear();
                SummaryText.Value = "ワールド未読込 (ファイル -> 新規ワールド / ワールドを開く)";
                SyncSelectedPropFromModel();
                SyncSelectedSplineFromModel();
                SyncSelectedJunctionFromModel();
                SyncSelectedBackgroundFromModel();
                return;
            }

            List<string> nextModelKeys = project.CollectModelKeys();

            ChunkPropPlacement? activeProp = Workspace.FindProp(Workspace.SelectedPropId.Value);
            if (activeProp is not null && !string.IsNullOrWhiteSpace(activeProp.ModelKey) && !nextModelKeys.Contains(activeProp.ModelKey))
            {
                nextModelKeys.Add(activeProp.ModelKey);
            }

            int activeBgIdx = Workspace.SelectedBackgroundModelIndex.Value;
            if (0 <= activeBgIdx && activeBgIdx < project.Placement.BackgroundModels.Count)
            {
                string bgKey = project.Placement.BackgroundModels[activeBgIdx];
                if (!string.IsNullOrWhiteSpace(bgKey) && !nextModelKeys.Contains(bgKey))
                {
                    nextModelKeys.Add(bgKey);
                }
            }

            List<string> nextTemplateKeys = project.CollectSplineTemplateKeys();

            SplinePlacementNode? activeSpline = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
            if (activeSpline is not null && !string.IsNullOrWhiteSpace(activeSpline.TemplateKey) && !nextTemplateKeys.Contains(activeSpline.TemplateKey))
            {
                nextTemplateKeys.Add(activeSpline.TemplateKey);
            }

            List<string> nextJunctionTemplateKeys = project.CollectJunctionTemplateKeys();

            JunctionPlacementNode? activeJunction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            if (activeJunction is not null
                && !string.IsNullOrWhiteSpace(activeJunction.TemplateKey)
                && !nextJunctionTemplateKeys.Contains(activeJunction.TemplateKey))
            {
                nextJunctionTemplateKeys.Add(activeJunction.TemplateKey);
            }

            List<string> nextCrossSections = project.CollectCrossSectionKeys();

            ObservableCollectionSync.SyncStrings(AvailableModelKeys, nextModelKeys, deferOnUiThread: IsCommittingProp || IsCommittingBackground);
            ObservableCollectionSync.SyncStrings(AvailableSplineTemplateKeys, nextTemplateKeys, deferOnUiThread: IsCommittingSpline);
            ObservableCollectionSync.SyncStrings(AvailableJunctionTemplateKeys, nextJunctionTemplateKeys, deferOnUiThread: IsCommittingJunction);
            ObservableCollectionSync.SyncStrings(AvailableCrossSectionKeys, nextCrossSections, deferOnUiThread: IsCommittingSpline || IsCommittingJunction);

            if (string.IsNullOrWhiteSpace(NewCurveExtrusionSectionKey.Value) && 0 < AvailableCrossSectionKeys.Count)
            {
                NewCurveExtrusionSectionKey.Value = AvailableCrossSectionKeys[0];
            }

            if (string.IsNullOrWhiteSpace(NewJunctionStaticPropModelKey.Value) && 0 < AvailableModelKeys.Count)
            {
                NewJunctionStaticPropModelKey.Value = AvailableModelKeys[0];
            }

            for (int i = 0; i < project.Placement.Connections.Count; i++)
            {
                ExplicitPortConnection conn = project.Placement.Connections[i];
                string fromPort = string.IsNullOrEmpty(conn.From.PortKey) ? conn.From.Kind.ToString() : conn.From.PortKey;
                string toPort = string.IsNullOrEmpty(conn.To.PortKey) ? conn.To.Kind.ToString() : conn.To.PortKey;
                ExplicitConnections.Add(new InspectorListEntry(
                    i,
                    $"[{i}] {conn.From.ElementId}.{fromPort} <-> {conn.To.ElementId}.{toPort}"));
            }

            HasExplicitConnections.Value = 0 < ExplicitConnections.Count;
            if (SelectedExplicitConnectionIndex.Value < 0 || ExplicitConnections.Count <= SelectedExplicitConnectionIndex.Value)
            {
                SelectedExplicitConnectionIndex.Value = 0 < ExplicitConnections.Count ? 0 : -1;
            }

            SummaryText.Value = $"タイトル: {project.WorldInfo.Title}\n著者: {project.WorldInfo.Author}\n保存先: {project.WorldDirectory}";
            foreach (Core.Commands.WorldFileTarget dirty in project.DirtyFiles)
            {
                DirtyFilesList.Add($"* [{dirty.Kind}] {dirty.RelativePath}");
            }

            foreach (string prot in project.ProtectedFiles)
            {
                ProtectedFilesList.Add($"🔒 {prot}");
            }

            SyncSelectedPropFromModel();
            SyncSelectedSplineFromModel();
            SyncSelectedJunctionFromModel();
            SyncSelectedBackgroundFromModel();
        }
        finally
        {
            IsSyncingProp = false;
            IsSyncingSpline = false;
            IsSyncingBackground = false;
            IsSyncingJunction = false;
        }
    }

    private void UpdateHasAnySelection()
    {
        HasAnySelection.Value = HasSelectedProp.Value
            || HasSelectedSpline.Value
            || HasSelectedJunction.Value
            || HasSelectedBackground.Value;
    }

    private void SyncSelectedBackgroundFromModel()
    {
        bool prevSync = IsSyncingBackground;
        IsSyncingBackground = true;
        try
        {
            WorldProject? project = Workspace.CurrentProject.Value;
            int bgIdx = Workspace.SelectedBackgroundModelIndex.Value;
            if (project is null || bgIdx < 0 || project.Placement.BackgroundModels.Count <= bgIdx)
            {
                HasSelectedBackground.Value = false;
                SelectedBackgroundIndexText.Value = string.Empty;
                UpdateHasAnySelection();
                return;
            }

            string key = project.Placement.BackgroundModels[bgIdx];
            if (!string.IsNullOrWhiteSpace(key) && !AvailableModelKeys.Contains(key))
            {
                AvailableModelKeys.Add(key);
            }

            HasSelectedBackground.Value = true;
            UpdateHasAnySelection();
            SelectedBackgroundIndexText.Value = $"#{bgIdx}";
            if (!IsCommittingBackground)
            {
                SelectedBackgroundModelKey.Value = string.Empty;
                SelectedBackgroundModelKey.Value = key;
            }
        }
        finally
        {
            IsSyncingBackground = prevSync;
        }
    }

    private void SyncSelectedPropFromModel()
    {
        bool prevSync = IsSyncingProp;
        IsSyncingProp = true;
        try
        {
            ChunkPropPlacement? prop = Workspace.FindProp(Workspace.SelectedPropId.Value);
            if (prop is null)
            {
                HasSelectedProp.Value = false;
                PropTitleText.Value = "3D プロップ";
                PropDisplayName.Value = string.Empty;
                SelectedPropIdText.Value = string.Empty;
                UpdateHasAnySelection();
                return;
            }

            if (!string.IsNullOrWhiteSpace(prop.ModelKey) && !AvailableModelKeys.Contains(prop.ModelKey))
            {
                AvailableModelKeys.Add(prop.ModelKey);
            }

            HasSelectedProp.Value = true;
            UpdateHasAnySelection();
            string? propDisplayName = string.IsNullOrWhiteSpace(prop.DisplayName) ? null : prop.DisplayName;
            PropTitleText.Value = string.IsNullOrEmpty(propDisplayName)
                ? "3D プロップ"
                : $"{propDisplayName}（プロップ）";
            if (!IsCommittingProp)
            {
                PropDisplayName.Value = propDisplayName ?? string.Empty;
            }

            SelectedPropIdText.Value = prop.Id;
            if (!IsCommittingProp)
            {
                SelectedPropModelKey.Value = string.Empty;
                SelectedPropModelKey.Value = prop.ModelKey;
            }
            PropChunkX.Value = prop.Chunk.X;
            PropChunkZ.Value = prop.Chunk.Z;
            PropLocalX.Value = (decimal)double.Round(prop.Pose.X, 3);
            PropLocalY.Value = (decimal)double.Round(prop.Pose.Y, 3);
            PropLocalZ.Value = (decimal)double.Round(prop.Pose.Z, 3);
            PropRotX.Value = (decimal)double.Round(prop.Pose.RotationX, 3);
            PropRotY.Value = (decimal)double.Round(prop.Pose.RotationY, 3);
            PropRotZ.Value = (decimal)double.Round(prop.Pose.RotationZ, 3);
        }
        finally
        {
            IsSyncingProp = prevSync;
        }
    }

    private void CommitPropDisplayName()
    {
        ChunkPropPlacement? current = Workspace.FindProp(Workspace.SelectedPropId.Value);
        if (current is null)
        {
            return;
        }

        IsCommittingProp = true;
        try
        {
            Workspace.SetPropDisplayName(current.Id, PropDisplayName.Value);
        }
        finally
        {
            IsCommittingProp = false;
        }
    }

    public void Dispose()
    {
        Disposables.Dispose();
    }
}
