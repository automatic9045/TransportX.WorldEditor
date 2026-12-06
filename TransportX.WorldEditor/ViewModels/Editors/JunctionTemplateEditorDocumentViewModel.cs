using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Controls;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// Document ViewModel for editing a single <c>Templates/Junctions/&lt;Key&gt;.csx</c> file:
/// Ports, Relays, wired <c>JunctionPathTemplate</c> (<c>Wire</c> + <c>Width</c> + rules + <c>TrafficDensity</c>),
/// auxiliary <c>AddCurve</c> curves (with crosswalk/stop-line extrusions &amp; props), static props, and <c>&lt;user-code&gt;</c>.
/// </summary>
public sealed partial class JunctionTemplateEditorDocumentViewModel : EditorDocumentBase
{
    public const int PathEditorTabIndex = 2;
    public const int CurveEditorTabIndex = 3;

    private const string AbsoluteAnchorOption = CurveRulesEditorViewModel.AbsoluteAnchorOption;

    private readonly WorldWorkspaceService Workspace;
    private bool IsSyncing;
    private bool IsUpdatingLists;
    private bool IsCommitting;

    public string TemplateKey { get; }

    public BindableReactiveProperty<string> RelativePath { get; }
    public BindableReactiveProperty<string> EditableTemplateKey { get; }
    public BindableReactiveProperty<bool> IsProtected { get; }
    public BindableReactiveProperty<bool> IsEditable { get; }
    public BindableReactiveProperty<bool> HasWarningBanner { get; }
    public BindableReactiveProperty<string> WarningBannerText { get; }
    public BindableReactiveProperty<string> UserCode { get; }
    public BindableReactiveProperty<int> CanvasVersion { get; }
    public BindableReactiveProperty<int> SelectedEditorTabIndex { get; }
    public BindableReactiveProperty<bool> Is3DPreviewMode { get; }
    public BindableReactiveProperty<bool> Show3DNetworkOverlay { get; }
    public BindableReactiveProperty<bool> IsPathWiringMode { get; }
    public BindableReactiveProperty<bool> ShowNormal2DHint { get; }
    public BindableReactiveProperty<bool> ShowWiring2DHint { get; }
    public BindableReactiveProperty<string> PathWiringStatusText { get; }
    public BindableReactiveProperty<JunctionWirePinSelection?> PendingWireFromPin { get; }

    public ReactiveCommand<Unit> SwitchTo2DPreviewCommand { get; }
    public ReactiveCommand<Unit> SwitchTo3DPreviewCommand { get; }
    public ReactiveCommand<Unit> Reset3DPreviewCameraCommand { get; }
    public ReactiveCommand<Unit> CancelPathWiringCommand { get; }
    public ReactiveCommand<Unit> RenameTemplateCommand { get; }
    public event Action? Reset3DCameraRequested;

    public ObservableCollection<string> AvailableLaneLayoutKeys { get; } = new();
    public ObservableCollection<string> AvailableCrossSectionKeys { get; } = new();
    public ObservableCollection<string> AvailableModelKeys { get; } = new();
    public ObservableCollection<string> AvailablePortKeys { get; } = new();
    public ObservableCollection<string> AvailableTrafficGroupKeys { get; } = new();
    public ObservableCollection<string> AvailablePathAnchorOptions { get; } = new();
    public ObservableCollection<string> AvailableCurveAnchorOptions { get; } = new();

    public IReadOnlyList<JunctionCurveSegmentKind> PathSegmentKinds { get; } =
    [
        JunctionCurveSegmentKind.StraightTo,
        JunctionCurveSegmentKind.BezierTo,
        JunctionCurveSegmentKind.StraightToEnd,
        JunctionCurveSegmentKind.BezierToEnd,
    ];

    public IReadOnlyList<JunctionWidthSegmentKind> WidthSegmentKinds { get; } =
    [
        JunctionWidthSegmentKind.Constant,
        JunctionWidthSegmentKind.TransitionTo,
    ];

    public IReadOnlyList<JunctionCurveOriginKind> CurveOriginKinds { get; } =
    [
        JunctionCurveOriginKind.AbsolutePose,
        JunctionCurveOriginKind.PortPinRelative,
    ];

    public IReadOnlyList<JunctionCurveSegmentKind> AuxSegmentKinds { get; } =
    [
        JunctionCurveSegmentKind.StraightTo,
        JunctionCurveSegmentKind.BezierTo,
    ];

    // Ports tab
    public ObservableCollection<JunctionPortRow> Ports { get; } = new();
    public BindableReactiveProperty<JunctionPortRow?> SelectedPort { get; }
    public BindableReactiveProperty<bool> HasSelectedPort { get; }
    public BindableReactiveProperty<string> PortKey { get; }
    public BindableReactiveProperty<string> PortLayoutKey { get; }
    public BindableReactiveProperty<decimal?> PortX { get; }
    public BindableReactiveProperty<decimal?> PortY { get; }
    public BindableReactiveProperty<decimal?> PortZ { get; }
    public BindableReactiveProperty<decimal?> PortRotX { get; }
    public BindableReactiveProperty<decimal?> PortRotY { get; }
    public BindableReactiveProperty<decimal?> PortRotZ { get; }

    // Relays tab
    public ObservableCollection<JunctionRelayRow> Relays { get; } = new();
    public BindableReactiveProperty<JunctionRelayRow?> SelectedRelay { get; }
    public BindableReactiveProperty<bool> HasSelectedRelay { get; }
    public BindableReactiveProperty<string> RelayInputKey { get; }
    public BindableReactiveProperty<string> RelayOutputKey { get; }
    public BindableReactiveProperty<string> RelayLayoutKey { get; }
    public BindableReactiveProperty<decimal?> RelayX { get; }
    public BindableReactiveProperty<decimal?> RelayY { get; }
    public BindableReactiveProperty<decimal?> RelayZ { get; }
    public BindableReactiveProperty<decimal?> RelayRotX { get; }
    public BindableReactiveProperty<decimal?> RelayRotY { get; }
    public BindableReactiveProperty<decimal?> RelayRotZ { get; }

    // Paths (Wire) tab
    public ObservableCollection<JunctionPathRow> Paths { get; } = new();
    public BindableReactiveProperty<JunctionPathRow?> SelectedPath { get; }
    public BindableReactiveProperty<bool> HasSelectedPath { get; }
    public BindableReactiveProperty<string> PathKey { get; }
    public BindableReactiveProperty<string> PathFromPortKey { get; }
    public BindableReactiveProperty<decimal?> PathFromPinIndex { get; }
    public BindableReactiveProperty<string> PathToPortKey { get; }
    public BindableReactiveProperty<decimal?> PathToPinIndex { get; }
    public BindableReactiveProperty<decimal?> PathTrafficDensityFactor { get; }
    public BindableReactiveProperty<string?> PathAllowedTrafficGroupKey { get; }

    public ObservableCollection<JunctionSegmentRow> PathSegments { get; } = new();
    public BindableReactiveProperty<JunctionSegmentRow?> SelectedPathSegment { get; }
    public BindableReactiveProperty<bool> HasSelectedPathSegment { get; }
    public IReadOnlyList<string> PathSegmentShapeLabels { get; } =
    [
        "直線",
        "曲線",
    ];

    public BindableReactiveProperty<JunctionCurveSegmentKind> PathSegKind { get; }
    public BindableReactiveProperty<int> PathSegShapeIndex { get; }
    public BindableReactiveProperty<bool> PathSegHasTargetPose { get; }
    public BindableReactiveProperty<bool> PathSegIsToEnd { get; }
    public BindableReactiveProperty<bool> PathSegIsBezier { get; }
    public BindableReactiveProperty<decimal?> PathSegX { get; }
    public BindableReactiveProperty<decimal?> PathSegY { get; }
    public BindableReactiveProperty<decimal?> PathSegZ { get; }
    public BindableReactiveProperty<decimal?> PathSegRotX { get; }
    public BindableReactiveProperty<decimal?> PathSegRotY { get; }
    public BindableReactiveProperty<decimal?> PathSegRotZ { get; }
    public BindableReactiveProperty<decimal?> PathSegHandleScale { get; }
    public BindableReactiveProperty<string> PathSegAnchorId { get; }

    public ObservableCollection<JunctionWidthRow> PathWidths { get; } = new();
    public BindableReactiveProperty<JunctionWidthRow?> SelectedPathWidth { get; }
    public BindableReactiveProperty<bool> HasSelectedPathWidth { get; }
    public BindableReactiveProperty<JunctionWidthSegmentKind> WidthKind { get; }
    public BindableReactiveProperty<bool> WidthIsTransition { get; }
    public BindableReactiveProperty<decimal?> WidthLeft { get; }
    public BindableReactiveProperty<decimal?> WidthRight { get; }
    public BindableReactiveProperty<string> WidthLengthAnchor { get; }
    public BindableReactiveProperty<decimal?> WidthLengthOffset { get; }
    public BindableReactiveProperty<string> WidthAnchorId { get; }

    public CurveRulesEditorViewModel PathRules { get; }
    public ObservableCollection<JunctionRulePropRow> PathProps => PathRules.Props;
    public BindableReactiveProperty<JunctionRulePropRow?> SelectedPathProp => PathRules.SelectedProp;
    public BindableReactiveProperty<bool> HasSelectedPathProp => PathRules.HasSelectedProp;
    public PropModelKeysEditorViewModel PathPropModelsEditor => PathRules.PropModelsEditor;
    public BindableReactiveProperty<decimal?> PathPropPosX => PathRules.PropPosX;
    public BindableReactiveProperty<decimal?> PathPropPosY => PathRules.PropPosY;
    public BindableReactiveProperty<decimal?> PathPropPosZ => PathRules.PropPosZ;
    public BindableReactiveProperty<decimal?> PathPropRotX => PathRules.PropRotX;
    public BindableReactiveProperty<decimal?> PathPropRotY => PathRules.PropRotY;
    public BindableReactiveProperty<decimal?> PathPropRotZ => PathRules.PropRotZ;
    public BindableReactiveProperty<string> PathPropFromAnchor => PathRules.PropFromAnchor;
    public BindableReactiveProperty<decimal?> PathPropFromOffset => PathRules.PropFromOffset;
    public BindableReactiveProperty<decimal?> PathPropSpan => PathRules.PropSpan;
    public BindableReactiveProperty<decimal?> PathPropInterval => PathRules.PropInterval;
    public BindableReactiveProperty<decimal?> PathPropCount => PathRules.PropCount;

    public ObservableCollection<JunctionRuleExtrusionRow> PathExtrusions => PathRules.Extrusions;
    public BindableReactiveProperty<JunctionRuleExtrusionRow?> SelectedPathExtrusion => PathRules.SelectedExtrusion;
    public BindableReactiveProperty<bool> HasSelectedPathExtrusion => PathRules.HasSelectedExtrusion;
    public BindableReactiveProperty<string> PathExtKey => PathRules.ExtKey;
    public BindableReactiveProperty<string> PathExtCrossSectionKey => PathRules.ExtCrossSectionKey;
    public BindableReactiveProperty<decimal?> PathExtOffsetX => PathRules.ExtOffsetX;
    public BindableReactiveProperty<decimal?> PathExtOffsetY => PathRules.ExtOffsetY;
    public BindableReactiveProperty<string> PathExtFromAnchor => PathRules.ExtFromAnchor;
    public BindableReactiveProperty<decimal?> PathExtFromOffset => PathRules.ExtFromOffset;
    public BindableReactiveProperty<bool> PathExtHasTo => PathRules.ExtHasTo;
    public BindableReactiveProperty<string> PathExtToAnchor => PathRules.ExtToAnchor;
    public BindableReactiveProperty<decimal?> PathExtToOffset => PathRules.ExtToOffset;

    // Auxiliary Curves (AddCurve) tab
    public ObservableCollection<JunctionCurveRow> Curves { get; } = new();
    public BindableReactiveProperty<JunctionCurveRow?> SelectedCurve { get; }
    public BindableReactiveProperty<bool> HasSelectedCurve { get; }
    public BindableReactiveProperty<string> CurveKey { get; }
    public BindableReactiveProperty<JunctionCurveOriginKind> CurveOriginKind { get; }
    public BindableReactiveProperty<bool> CurveOriginIsPortPin { get; }
    public BindableReactiveProperty<string> CurveOriginPortKey { get; }
    public BindableReactiveProperty<decimal?> CurveOriginPinIndex { get; }
    public BindableReactiveProperty<bool> CurveOriginHasOffset { get; }
    public BindableReactiveProperty<decimal?> CurveOriginX { get; }
    public BindableReactiveProperty<decimal?> CurveOriginY { get; }
    public BindableReactiveProperty<decimal?> CurveOriginZ { get; }
    public BindableReactiveProperty<decimal?> CurveOriginRotX { get; }
    public BindableReactiveProperty<decimal?> CurveOriginRotY { get; }
    public BindableReactiveProperty<decimal?> CurveOriginRotZ { get; }

    public ObservableCollection<JunctionSegmentRow> CurveSegments { get; } = new();
    public BindableReactiveProperty<JunctionSegmentRow?> SelectedCurveSegment { get; }
    public BindableReactiveProperty<bool> HasSelectedCurveSegment { get; }
    public BindableReactiveProperty<JunctionCurveSegmentKind> CurveSegKind { get; }
    public BindableReactiveProperty<bool> CurveSegIsBezier { get; }
    public BindableReactiveProperty<decimal?> CurveSegX { get; }
    public BindableReactiveProperty<decimal?> CurveSegY { get; }
    public BindableReactiveProperty<decimal?> CurveSegZ { get; }
    public BindableReactiveProperty<decimal?> CurveSegRotX { get; }
    public BindableReactiveProperty<decimal?> CurveSegRotY { get; }
    public BindableReactiveProperty<decimal?> CurveSegRotZ { get; }
    public BindableReactiveProperty<decimal?> CurveSegHandleScale { get; }
    public BindableReactiveProperty<string> CurveSegAnchorId { get; }

    public CurveRulesEditorViewModel CurveRules { get; }
    public ObservableCollection<JunctionRulePropRow> CurveProps => CurveRules.Props;
    public BindableReactiveProperty<JunctionRulePropRow?> SelectedCurveProp => CurveRules.SelectedProp;
    public BindableReactiveProperty<bool> HasSelectedCurveProp => CurveRules.HasSelectedProp;
    public PropModelKeysEditorViewModel CurvePropModelsEditor => CurveRules.PropModelsEditor;
    public BindableReactiveProperty<decimal?> CurvePropPosX => CurveRules.PropPosX;
    public BindableReactiveProperty<decimal?> CurvePropPosY => CurveRules.PropPosY;
    public BindableReactiveProperty<decimal?> CurvePropPosZ => CurveRules.PropPosZ;
    public BindableReactiveProperty<decimal?> CurvePropRotX => CurveRules.PropRotX;
    public BindableReactiveProperty<decimal?> CurvePropRotY => CurveRules.PropRotY;
    public BindableReactiveProperty<decimal?> CurvePropRotZ => CurveRules.PropRotZ;
    public BindableReactiveProperty<string> CurvePropFromAnchor => CurveRules.PropFromAnchor;
    public BindableReactiveProperty<decimal?> CurvePropFromOffset => CurveRules.PropFromOffset;
    public BindableReactiveProperty<decimal?> CurvePropSpan => CurveRules.PropSpan;
    public BindableReactiveProperty<decimal?> CurvePropInterval => CurveRules.PropInterval;
    public BindableReactiveProperty<decimal?> CurvePropCount => CurveRules.PropCount;

    public ObservableCollection<JunctionRuleExtrusionRow> CurveExtrusions => CurveRules.Extrusions;
    public BindableReactiveProperty<JunctionRuleExtrusionRow?> SelectedCurveExtrusion => CurveRules.SelectedExtrusion;
    public BindableReactiveProperty<bool> HasSelectedCurveExtrusion => CurveRules.HasSelectedExtrusion;
    public BindableReactiveProperty<string> CurveExtKey => CurveRules.ExtKey;
    public BindableReactiveProperty<string> CurveExtCrossSectionKey => CurveRules.ExtCrossSectionKey;
    public BindableReactiveProperty<decimal?> CurveExtOffsetX => CurveRules.ExtOffsetX;
    public BindableReactiveProperty<decimal?> CurveExtOffsetY => CurveRules.ExtOffsetY;
    public BindableReactiveProperty<string> CurveExtFromAnchor => CurveRules.ExtFromAnchor;
    public BindableReactiveProperty<decimal?> CurveExtFromOffset => CurveRules.ExtFromOffset;
    public BindableReactiveProperty<bool> CurveExtHasTo => CurveRules.ExtHasTo;
    public BindableReactiveProperty<string> CurveExtToAnchor => CurveRules.ExtToAnchor;
    public BindableReactiveProperty<decimal?> CurveExtToOffset => CurveRules.ExtToOffset;

    // Static Props tab
    public ObservableCollection<JunctionStaticPropRow> StaticProps { get; } = new();
    public BindableReactiveProperty<JunctionStaticPropRow?> SelectedStaticProp { get; }
    public BindableReactiveProperty<bool> HasSelectedStaticProp { get; }
    public BindableReactiveProperty<string> StaticPropModelKey { get; }
    public BindableReactiveProperty<decimal?> StaticPropX { get; }
    public BindableReactiveProperty<decimal?> StaticPropY { get; }
    public BindableReactiveProperty<decimal?> StaticPropZ { get; }
    public BindableReactiveProperty<decimal?> StaticPropRotX { get; }
    public BindableReactiveProperty<decimal?> StaticPropRotY { get; }
    public BindableReactiveProperty<decimal?> StaticPropRotZ { get; }

    // Commands
    public ReactiveCommand<Unit> AddPortCommand { get; }
    public ReactiveCommand<Unit> RemovePortCommand { get; }
    public ReactiveCommand<Unit> MovePortUpCommand { get; }
    public ReactiveCommand<Unit> MovePortDownCommand { get; }

    public ReactiveCommand<Unit> AddRelayCommand { get; }
    public ReactiveCommand<Unit> RemoveRelayCommand { get; }
    public ReactiveCommand<Unit> MoveRelayUpCommand { get; }
    public ReactiveCommand<Unit> MoveRelayDownCommand { get; }

    public ReactiveCommand<Unit> AddPathCommand { get; }
    public ReactiveCommand<Unit> RemovePathCommand { get; }
    public ReactiveCommand<Unit> MovePathUpCommand { get; }
    public ReactiveCommand<Unit> MovePathDownCommand { get; }
    public ReactiveCommand<Unit> ClearTrafficDensityCommand { get; }
    public ReactiveCommand<Unit> ClearAllowedTrafficCommand { get; }
    public ReactiveCommand<Unit> AddPathSegmentCommand { get; }
    public ReactiveCommand<Unit> RemovePathSegmentCommand { get; }
    public ReactiveCommand<Unit> MovePathSegmentUpCommand { get; }
    public ReactiveCommand<Unit> MovePathSegmentDownCommand { get; }
    public ReactiveCommand<Unit> AddPathWidthCommand { get; }
    public ReactiveCommand<Unit> RemovePathWidthCommand { get; }
    public ReactiveCommand<Unit> MovePathWidthUpCommand { get; }
    public ReactiveCommand<Unit> MovePathWidthDownCommand { get; }
    public ReactiveCommand<Unit> AddPathPropCommand => PathRules.AddPropCommand;
    public ReactiveCommand<Unit> RemovePathPropCommand => PathRules.RemovePropCommand;
    public ReactiveCommand<Unit> MovePathPropUpCommand => PathRules.MovePropUpCommand;
    public ReactiveCommand<Unit> MovePathPropDownCommand => PathRules.MovePropDownCommand;
    public ReactiveCommand<Unit> AddPathExtrusionCommand => PathRules.AddExtrusionCommand;
    public ReactiveCommand<Unit> RemovePathExtrusionCommand => PathRules.RemoveExtrusionCommand;
    public ReactiveCommand<Unit> MovePathExtrusionUpCommand => PathRules.MoveExtrusionUpCommand;
    public ReactiveCommand<Unit> MovePathExtrusionDownCommand => PathRules.MoveExtrusionDownCommand;

    public ReactiveCommand<Unit> AddCurveCommand { get; }
    public ReactiveCommand<Unit> RemoveCurveCommand { get; }
    public ReactiveCommand<Unit> MoveCurveUpCommand { get; }
    public ReactiveCommand<Unit> MoveCurveDownCommand { get; }
    public ReactiveCommand<Unit> AddCurveSegmentCommand { get; }
    public ReactiveCommand<Unit> RemoveCurveSegmentCommand { get; }
    public ReactiveCommand<Unit> MoveCurveSegmentUpCommand { get; }
    public ReactiveCommand<Unit> MoveCurveSegmentDownCommand { get; }
    public ReactiveCommand<Unit> AddCurvePropCommand => CurveRules.AddPropCommand;
    public ReactiveCommand<Unit> RemoveCurvePropCommand => CurveRules.RemovePropCommand;
    public ReactiveCommand<Unit> MoveCurvePropUpCommand => CurveRules.MovePropUpCommand;
    public ReactiveCommand<Unit> MoveCurvePropDownCommand => CurveRules.MovePropDownCommand;
    public ReactiveCommand<Unit> AddCurveExtrusionCommand => CurveRules.AddExtrusionCommand;
    public ReactiveCommand<Unit> RemoveCurveExtrusionCommand => CurveRules.RemoveExtrusionCommand;
    public ReactiveCommand<Unit> MoveCurveExtrusionUpCommand => CurveRules.MoveExtrusionUpCommand;
    public ReactiveCommand<Unit> MoveCurveExtrusionDownCommand => CurveRules.MoveExtrusionDownCommand;

    public ReactiveCommand<Unit> AddStaticPropCommand { get; }
    public ReactiveCommand<Unit> RemoveStaticPropCommand { get; }
    public ReactiveCommand<Unit> MoveStaticPropUpCommand { get; }
    public ReactiveCommand<Unit> MoveStaticPropDownCommand { get; }

    public JunctionTemplateEditorDocumentViewModel(WorldWorkspaceService workspace, string templateKey)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(templateKey);

        Workspace = workspace;
        TemplateKey = templateKey;
        Id = $"Doc_JunctionTemplate_{templateKey}";
        Title = $"JunctionTpl: {templateKey}";

        RelativePath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        EditableTemplateKey = new BindableReactiveProperty<string>(templateKey).AddTo(Disposables);
        IsProtected = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsEditable = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        HasWarningBanner = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        WarningBannerText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        UserCode = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CanvasVersion = new BindableReactiveProperty<int>(0).AddTo(Disposables);
        SelectedEditorTabIndex = new BindableReactiveProperty<int>(0).AddTo(Disposables);
        Is3DPreviewMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        Show3DNetworkOverlay = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        IsPathWiringMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ShowNormal2DHint = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowWiring2DHint = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PathWiringStatusText = new BindableReactiveProperty<string>("結線モード: 始点ピンをクリックしてください").AddTo(Disposables);
        PendingWireFromPin = new BindableReactiveProperty<JunctionWirePinSelection?>(null).AddTo(Disposables);

        SwitchTo2DPreviewCommand = new ReactiveCommand<Unit>(_ => Is3DPreviewMode.Value = false).AddTo(Disposables);
        SwitchTo3DPreviewCommand = new ReactiveCommand<Unit>(_ => Is3DPreviewMode.Value = true).AddTo(Disposables);
        Reset3DPreviewCameraCommand = new ReactiveCommand<Unit>(_ => Reset3DCameraRequested?.Invoke()).AddTo(Disposables);
        CancelPathWiringCommand = new ReactiveCommand<Unit>(_ =>
        {
            PendingWireFromPin.Value = null;
            IsPathWiringMode.Value = false;
        }).AddTo(Disposables);
        RenameTemplateCommand = new ReactiveCommand<Unit>(_ => Workspace.RenameJunctionTemplate(TemplateKey, EditableTemplateKey.Value)).AddTo(Disposables);

        IsPathWiringMode.Skip(1).Subscribe(enabled =>
        {
            if (enabled)
            {
                Is3DPreviewMode.Value = false;
                SelectedEditorTabIndex.Value = PathEditorTabIndex;
                PendingWireFromPin.Value = null;
                PathWiringStatusText.Value = "結線モード: 始点ピンをクリックしてください";
            }
            else
            {
                PendingWireFromPin.Value = null;
            }

            Update2DHintFlags();
        }).AddTo(Disposables);

        Is3DPreviewMode.Skip(1).Subscribe(is3D =>
        {
            if (is3D && IsPathWiringMode.Value)
            {
                IsPathWiringMode.Value = false;
            }

            Update2DHintFlags();
        }).AddTo(Disposables);

        SelectedEditorTabIndex.Skip(1).Subscribe(tabIndex =>
        {
            if (tabIndex != PathEditorTabIndex && IsPathWiringMode.Value)
            {
                IsPathWiringMode.Value = false;
            }
        }).AddTo(Disposables);

        SelectedPort = new BindableReactiveProperty<JunctionPortRow?>(null).AddTo(Disposables);
        HasSelectedPort = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PortLayoutKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PortX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PortY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PortZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PortRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PortRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PortRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        SelectedRelay = new BindableReactiveProperty<JunctionRelayRow?>(null).AddTo(Disposables);
        HasSelectedRelay = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        RelayInputKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        RelayOutputKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        RelayLayoutKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        RelayX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        RelayY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        RelayZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        RelayRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        RelayRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        RelayRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        SelectedPath = new BindableReactiveProperty<JunctionPathRow?>(null).AddTo(Disposables);
        HasSelectedPath = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PathKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PathFromPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PathFromPinIndex = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathToPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PathToPinIndex = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathTrafficDensityFactor = new BindableReactiveProperty<decimal?>(null).AddTo(Disposables);
        PathAllowedTrafficGroupKey = new BindableReactiveProperty<string?>(null).AddTo(Disposables);

        SelectedPathSegment = new BindableReactiveProperty<JunctionSegmentRow?>(null).AddTo(Disposables);
        HasSelectedPathSegment = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PathSegKind = new BindableReactiveProperty<JunctionCurveSegmentKind>(JunctionCurveSegmentKind.BezierToEnd).AddTo(Disposables);
        PathSegShapeIndex = new BindableReactiveProperty<int>(1).AddTo(Disposables);
        PathSegHasTargetPose = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PathSegIsToEnd = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        PathSegIsBezier = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        PathSegX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PathSegHandleScale = new BindableReactiveProperty<decimal?>(0.5m).AddTo(Disposables);
        PathSegAnchorId = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        SelectedPathWidth = new BindableReactiveProperty<JunctionWidthRow?>(null).AddTo(Disposables);
        HasSelectedPathWidth = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        WidthKind = new BindableReactiveProperty<JunctionWidthSegmentKind>(JunctionWidthSegmentKind.Constant).AddTo(Disposables);
        WidthIsTransition = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        WidthLeft = new BindableReactiveProperty<decimal?>(2m).AddTo(Disposables);
        WidthRight = new BindableReactiveProperty<decimal?>(2m).AddTo(Disposables);
        WidthLengthAnchor = new BindableReactiveProperty<string>(AbsoluteAnchorOption).AddTo(Disposables);
        WidthLengthOffset = new BindableReactiveProperty<decimal?>(5m).AddTo(Disposables);
        WidthAnchorId = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        PathRules = new CurveRulesEditorViewModel(
            Workspace,
            TemplateKey,
            "パス",
            "Path",
            "断面押し出し",
            AvailableModelKeys,
            AvailableCrossSectionKeys,
            AvailablePathAnchorOptions,
            () =>
            {
                JunctionPathRow? pRow = SelectedPath.Value;
                JunctionPathTemplateModel? path = GetSelectedPathModel();
                return pRow is not null && path is not null
                    ? new CurveRulesEditorViewModel.OwnerContext(pRow.Index, pRow.Key, path.Props, path.Extrusions)
                    : null;
            },
            static (draft, idx) => 0 <= idx && idx < draft.Paths.Count ? draft.Paths[idx].Props : null,
            static (draft, idx) => 0 <= idx && idx < draft.Paths.Count ? draft.Paths[idx].Extrusions : null,
            () => IsSyncing,
            () => IsUpdatingLists,
            (selector, idx, delta, desc) =>
            {
                bool moved = TryMoveTemplateListItem(selector, idx, delta, desc, out int nextIdx);
                return (moved, nextIdx);
            },
            (selector, idx, delta, desc) =>
            {
                bool moved = TryMoveTemplateListItem(selector, idx, delta, desc, out int nextIdx);
                return (moved, nextIdx);
            }).AddTo(Disposables);

        SelectedCurve = new BindableReactiveProperty<JunctionCurveRow?>(null).AddTo(Disposables);
        HasSelectedCurve = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CurveKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CurveOriginKind = new BindableReactiveProperty<JunctionCurveOriginKind>(JunctionCurveOriginKind.AbsolutePose).AddTo(Disposables);
        CurveOriginIsPortPin = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CurveOriginPortKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        CurveOriginPinIndex = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginHasOffset = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CurveOriginX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveOriginRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        SelectedCurveSegment = new BindableReactiveProperty<JunctionSegmentRow?>(null).AddTo(Disposables);
        HasSelectedCurveSegment = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CurveSegKind = new BindableReactiveProperty<JunctionCurveSegmentKind>(JunctionCurveSegmentKind.StraightTo).AddTo(Disposables);
        CurveSegIsBezier = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CurveSegX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CurveSegHandleScale = new BindableReactiveProperty<decimal?>(0.5m).AddTo(Disposables);
        CurveSegAnchorId = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        CurveRules = new CurveRulesEditorViewModel(
            Workspace,
            TemplateKey,
            "補助曲線",
            "Curve",
            "断面押し出し（横断歩道・停止線等）",
            AvailableModelKeys,
            AvailableCrossSectionKeys,
            AvailableCurveAnchorOptions,
            () =>
            {
                JunctionCurveRow? cRow = SelectedCurve.Value;
                JunctionCurveTemplateModel? curve = GetSelectedCurveModel();
                return cRow is not null && curve is not null
                    ? new CurveRulesEditorViewModel.OwnerContext(cRow.Index, cRow.Key, curve.Props, curve.Extrusions)
                    : null;
            },
            static (draft, idx) => 0 <= idx && idx < draft.Curves.Count ? draft.Curves[idx].Props : null,
            static (draft, idx) => 0 <= idx && idx < draft.Curves.Count ? draft.Curves[idx].Extrusions : null,
            () => IsSyncing,
            () => IsUpdatingLists,
            (selector, idx, delta, desc) =>
            {
                bool moved = TryMoveTemplateListItem(selector, idx, delta, desc, out int nextIdx);
                return (moved, nextIdx);
            },
            (selector, idx, delta, desc) =>
            {
                bool moved = TryMoveTemplateListItem(selector, idx, delta, desc, out int nextIdx);
                return (moved, nextIdx);
            }).AddTo(Disposables);

        SelectedStaticProp = new BindableReactiveProperty<JunctionStaticPropRow?>(null).AddTo(Disposables);
        HasSelectedStaticProp = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        StaticPropModelKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        StaticPropX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        StaticPropY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        StaticPropZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        StaticPropRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        StaticPropRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        StaticPropRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        AddPortCommand = new ReactiveCommand<Unit>(_ => AddPort()).AddTo(Disposables);
        RemovePortCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedPort()).AddTo(Disposables);
        MovePortUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPort(-1)).AddTo(Disposables);
        MovePortDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPort(1)).AddTo(Disposables);

        AddRelayCommand = new ReactiveCommand<Unit>(_ => AddRelay()).AddTo(Disposables);
        RemoveRelayCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedRelay()).AddTo(Disposables);
        MoveRelayUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedRelay(-1)).AddTo(Disposables);
        MoveRelayDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedRelay(1)).AddTo(Disposables);

        AddPathCommand = new ReactiveCommand<Unit>(_ => AddPath()).AddTo(Disposables);
        RemovePathCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedPath()).AddTo(Disposables);
        MovePathUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPath(-1)).AddTo(Disposables);
        MovePathDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPath(1)).AddTo(Disposables);
        ClearTrafficDensityCommand = new ReactiveCommand<Unit>(_ => PathTrafficDensityFactor.Value = null).AddTo(Disposables);
        ClearAllowedTrafficCommand = new ReactiveCommand<Unit>(_ => PathAllowedTrafficGroupKey.Value = null).AddTo(Disposables);
        AddPathSegmentCommand = new ReactiveCommand<Unit>(_ => AddPathSegment()).AddTo(Disposables);
        RemovePathSegmentCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedPathSegment()).AddTo(Disposables);
        MovePathSegmentUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPathSegment(-1)).AddTo(Disposables);
        MovePathSegmentDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPathSegment(1)).AddTo(Disposables);
        AddPathWidthCommand = new ReactiveCommand<Unit>(_ => AddPathWidth()).AddTo(Disposables);
        RemovePathWidthCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedPathWidth()).AddTo(Disposables);
        MovePathWidthUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPathWidth(-1)).AddTo(Disposables);
        MovePathWidthDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedPathWidth(1)).AddTo(Disposables);

        AddCurveCommand = new ReactiveCommand<Unit>(_ => AddCurve()).AddTo(Disposables);
        RemoveCurveCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedCurve()).AddTo(Disposables);
        MoveCurveUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedCurve(-1)).AddTo(Disposables);
        MoveCurveDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedCurve(1)).AddTo(Disposables);
        AddCurveSegmentCommand = new ReactiveCommand<Unit>(_ => AddCurveSegment()).AddTo(Disposables);
        RemoveCurveSegmentCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedCurveSegment()).AddTo(Disposables);
        MoveCurveSegmentUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedCurveSegment(-1)).AddTo(Disposables);
        MoveCurveSegmentDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedCurveSegment(1)).AddTo(Disposables);

        AddStaticPropCommand = new ReactiveCommand<Unit>(_ => AddStaticProp()).AddTo(Disposables);
        RemoveStaticPropCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedStaticProp()).AddTo(Disposables);
        MoveStaticPropUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedStaticProp(-1)).AddTo(Disposables);
        MoveStaticPropDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedStaticProp(1)).AddTo(Disposables);

        SelectedPort.Subscribe(_ => { if (!IsUpdatingLists) SyncPortInspector(); }).AddTo(Disposables);
        HookCommit(PortKey, CommitSelectedPort);
        HookCommit(PortLayoutKey, CommitSelectedPort);
        HookCommit(PortX, CommitSelectedPort);
        HookCommit(PortY, CommitSelectedPort);
        HookCommit(PortZ, CommitSelectedPort);
        HookCommit(PortRotX, CommitSelectedPort);
        HookCommit(PortRotY, CommitSelectedPort);
        HookCommit(PortRotZ, CommitSelectedPort);

        SelectedRelay.Subscribe(_ => { if (!IsUpdatingLists) SyncRelayInspector(); }).AddTo(Disposables);
        HookCommit(RelayInputKey, CommitSelectedRelay);
        HookCommit(RelayOutputKey, CommitSelectedRelay);
        HookCommit(RelayLayoutKey, CommitSelectedRelay);
        HookCommit(RelayX, CommitSelectedRelay);
        HookCommit(RelayY, CommitSelectedRelay);
        HookCommit(RelayZ, CommitSelectedRelay);
        HookCommit(RelayRotX, CommitSelectedRelay);
        HookCommit(RelayRotY, CommitSelectedRelay);
        HookCommit(RelayRotZ, CommitSelectedRelay);

        SelectedPath.Subscribe(_ => { if (!IsUpdatingLists) SyncPathInspector(); }).AddTo(Disposables);
        HookCommit(PathKey, CommitSelectedPathMeta);
        HookCommit(PathFromPortKey, CommitSelectedPathMeta);
        HookCommit(PathFromPinIndex, CommitSelectedPathMeta);
        HookCommit(PathToPortKey, CommitSelectedPathMeta);
        HookCommit(PathToPinIndex, CommitSelectedPathMeta);
        HookCommit(PathTrafficDensityFactor, CommitSelectedPathMeta);
        HookCommit(PathAllowedTrafficGroupKey, CommitSelectedPathMeta);

        SelectedPathSegment.Subscribe(_ => { if (!IsUpdatingLists) SyncPathSegmentInspector(); }).AddTo(Disposables);
        HookCommit(PathSegKind, CommitSelectedPathSegment);
        HookCommit(PathSegShapeIndex, CommitSelectedPathSegmentShape);
        HookCommit(PathSegX, CommitSelectedPathSegment);
        HookCommit(PathSegY, CommitSelectedPathSegment);
        HookCommit(PathSegZ, CommitSelectedPathSegment);
        HookCommit(PathSegRotX, CommitSelectedPathSegment);
        HookCommit(PathSegRotY, CommitSelectedPathSegment);
        HookCommit(PathSegRotZ, CommitSelectedPathSegment);
        HookCommit(PathSegHandleScale, CommitSelectedPathSegment);
        HookCommit(PathSegAnchorId, CommitSelectedPathSegment);

        SelectedPathWidth.Subscribe(_ => { if (!IsUpdatingLists) SyncPathWidthInspector(); }).AddTo(Disposables);
        HookCommit(WidthKind, CommitSelectedPathWidth);
        HookCommit(WidthLeft, CommitSelectedPathWidth);
        HookCommit(WidthRight, CommitSelectedPathWidth);
        HookCommit(WidthLengthAnchor, CommitSelectedPathWidth);
        HookCommit(WidthLengthOffset, CommitSelectedPathWidth);
        HookCommit(WidthAnchorId, CommitSelectedPathWidth);

        SelectedCurve.Subscribe(_ => { if (!IsUpdatingLists) SyncCurveInspector(); }).AddTo(Disposables);
        HookCommit(CurveKey, CommitSelectedCurveMeta);
        HookCommit(CurveOriginKind, CommitSelectedCurveMeta);
        HookCommit(CurveOriginPortKey, CommitSelectedCurveMeta);
        HookCommit(CurveOriginPinIndex, CommitSelectedCurveMeta);
        HookCommit(CurveOriginHasOffset, CommitSelectedCurveMeta);
        HookCommit(CurveOriginX, CommitSelectedCurveMeta);
        HookCommit(CurveOriginY, CommitSelectedCurveMeta);
        HookCommit(CurveOriginZ, CommitSelectedCurveMeta);
        HookCommit(CurveOriginRotX, CommitSelectedCurveMeta);
        HookCommit(CurveOriginRotY, CommitSelectedCurveMeta);
        HookCommit(CurveOriginRotZ, CommitSelectedCurveMeta);

        SelectedCurveSegment.Subscribe(_ => { if (!IsUpdatingLists) SyncCurveSegmentInspector(); }).AddTo(Disposables);
        HookCommit(CurveSegKind, CommitSelectedCurveSegment);
        HookCommit(CurveSegX, CommitSelectedCurveSegment);
        HookCommit(CurveSegY, CommitSelectedCurveSegment);
        HookCommit(CurveSegZ, CommitSelectedCurveSegment);
        HookCommit(CurveSegRotX, CommitSelectedCurveSegment);
        HookCommit(CurveSegRotY, CommitSelectedCurveSegment);
        HookCommit(CurveSegRotZ, CommitSelectedCurveSegment);
        HookCommit(CurveSegHandleScale, CommitSelectedCurveSegment);
        HookCommit(CurveSegAnchorId, CommitSelectedCurveSegment);

        SelectedStaticProp.Subscribe(_ => { if (!IsUpdatingLists) SyncStaticPropInspector(); }).AddTo(Disposables);
        HookCommit(StaticPropModelKey, CommitSelectedStaticProp);
        HookCommit(StaticPropX, CommitSelectedStaticProp);
        HookCommit(StaticPropY, CommitSelectedStaticProp);
        HookCommit(StaticPropZ, CommitSelectedStaticProp);
        HookCommit(StaticPropRotX, CommitSelectedStaticProp);
        HookCommit(StaticPropRotY, CommitSelectedStaticProp);
        HookCommit(StaticPropRotZ, CommitSelectedStaticProp);

        HookCommit(UserCode, CommitUserCode);

        Workspace.ProjectRevision.Subscribe(_ => SyncFromModel()).AddTo(Disposables);
        SyncFromModel();
        BindDirtyTitle(
            Workspace,
            $"JunctionTpl: {TemplateKey}",
            (project, target) =>
            {
                if (target.Kind != WorldFileKind.JunctionTemplateCsx)
                {
                    return false;
                }

                return project.JunctionTemplates.TryGetValue(TemplateKey, out JunctionTemplateDocument? doc)
                    && string.Equals(
                        WorldProject.NormalizeRelativePath(target.RelativePath),
                        WorldProject.NormalizeRelativePath(doc.RelativePath),
                        StringComparison.OrdinalIgnoreCase);
            });
    }

    public WorldProject? GetProject() => Workspace.CurrentProject.Value;
    public WorldWorkspaceService GetWorkspace() => Workspace;

    public JunctionTemplateDocument? GetDocument()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        return project is not null && project.JunctionTemplates.TryGetValue(TemplateKey, out JunctionTemplateDocument? doc)
            ? doc
            : null;
    }

    public void SelectPortIndex(int index)
    {
        if (0 <= index && index < Ports.Count)
        {
            SelectedPort.Value = Ports[index];
        }
    }

    public void SelectRelayIndex(int index)
    {
        if (0 <= index && index < Relays.Count)
        {
            SelectedRelay.Value = Relays[index];
        }
    }

    public void SelectPathIndex(int index)
    {
        if (0 <= index && index < Paths.Count)
        {
            SelectedPath.Value = Paths[index];
        }
    }

    public void SelectCurveIndex(int index)
    {
        if (0 <= index && index < Curves.Count)
        {
            SelectedCurve.Value = Curves[index];
        }
    }

    private void Update2DHintFlags()
    {
        bool is2D = !Is3DPreviewMode.Value;
        ShowNormal2DHint.Value = is2D && !IsPathWiringMode.Value;
        ShowWiring2DHint.Value = is2D && IsPathWiringMode.Value;
    }

    public void SelectPathSegment(int pathIndex, int segmentIndex)
    {
        SelectedEditorTabIndex.Value = PathEditorTabIndex;
        if (0 <= pathIndex && pathIndex < Paths.Count)
        {
            SelectedPath.Value = Paths[pathIndex];
            if (0 <= segmentIndex && segmentIndex < PathSegments.Count)
            {
                SelectedPathSegment.Value = PathSegments[segmentIndex];
            }
        }
    }

    public void SelectCurveSegment(int curveIndex, int segmentIndex)
    {
        SelectedEditorTabIndex.Value = CurveEditorTabIndex;
        if (0 <= curveIndex && curveIndex < Curves.Count)
        {
            SelectedCurve.Value = Curves[curveIndex];
            if (0 <= segmentIndex && segmentIndex < CurveSegments.Count)
            {
                SelectedCurveSegment.Value = CurveSegments[segmentIndex];
            }
        }
    }

    public void MovePathSegmentFromCanvas(int pathIndex, int segmentIndex, double x, double z)
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null
            || pathIndex < 0
            || doc.Paths.Count <= pathIndex
            || segmentIndex < 0
            || doc.Paths[pathIndex].Segments.Count <= segmentIndex)
        {
            return;
        }

        JunctionCurveSegment current = doc.Paths[pathIndex].Segments[segmentIndex];
        if (current.Kind is not (JunctionCurveSegmentKind.StraightTo or JunctionCurveSegmentKind.BezierTo))
        {
            return;
        }

        double roundedX = Math.Round(x, 2);
        double roundedZ = Math.Round(z, 2);
        string pathKey = doc.Paths[pathIndex].Key;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pathKey}' の経由点 #{segmentIndex} を移動",
            draft =>
            {
                if (0 <= pathIndex && pathIndex < draft.Paths.Count
                    && 0 <= segmentIndex && segmentIndex < draft.Paths[pathIndex].Segments.Count)
                {
                    JunctionCurveSegment seg = draft.Paths[pathIndex].Segments[segmentIndex];
                    if (seg.Kind is JunctionCurveSegmentKind.StraightTo or JunctionCurveSegmentKind.BezierTo)
                    {
                        draft.Paths[pathIndex].Segments[segmentIndex] = seg with
                        {
                            TargetPose = seg.TargetPose with { X = roundedX, Z = roundedZ },
                        };
                    }
                }
            },
            $"JunctionTemplate.{TemplateKey}.PathSegDrag.{pathIndex}.{segmentIndex}");
    }

    public void MoveCurveSegmentFromCanvas(int curveIndex, int segmentIndex, double x, double z)
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null
            || curveIndex < 0
            || doc.Curves.Count <= curveIndex
            || segmentIndex < 0
            || doc.Curves[curveIndex].Segments.Count <= segmentIndex)
        {
            return;
        }

        JunctionCurveSegment current = doc.Curves[curveIndex].Segments[segmentIndex];
        if (current.Kind is not (JunctionCurveSegmentKind.StraightTo or JunctionCurveSegmentKind.BezierTo))
        {
            return;
        }

        double roundedX = Math.Round(x, 2);
        double roundedZ = Math.Round(z, 2);
        string curveKey = doc.Curves[curveIndex].Key;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{curveKey}' の経由点 #{segmentIndex} を移動",
            draft =>
            {
                if (0 <= curveIndex && curveIndex < draft.Curves.Count
                    && 0 <= segmentIndex && segmentIndex < draft.Curves[curveIndex].Segments.Count)
                {
                    JunctionCurveSegment seg = draft.Curves[curveIndex].Segments[segmentIndex];
                    if (seg.Kind is JunctionCurveSegmentKind.StraightTo or JunctionCurveSegmentKind.BezierTo)
                    {
                        draft.Curves[curveIndex].Segments[segmentIndex] = seg with
                        {
                            TargetPose = seg.TargetPose with { X = roundedX, Z = roundedZ },
                        };
                    }
                }
            },
            $"JunctionTemplate.{TemplateKey}.CurveSegDrag.{curveIndex}.{segmentIndex}");
    }

    public void MovePortFromCanvas(int index, double x, double z)
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null || index < 0 || doc.Ports.Count <= index)
        {
            return;
        }

        double roundedX = Math.Round(x, 2);
        double roundedZ = Math.Round(z, 2);
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"ポート '{doc.Ports[index].Key}' を移動",
            draft =>
            {
                if (0 <= index && index < draft.Ports.Count)
                {
                    JunctionPortDefinition p = draft.Ports[index];
                    draft.Ports[index] = p with { Pose = p.Pose with { X = roundedX, Z = roundedZ } };
                }
            },
            $"JunctionTemplate.{TemplateKey}.PortDrag.{index}");
    }

    public void MoveRelayFromCanvas(int index, double x, double z)
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null || index < 0 || doc.Relays.Count <= index)
        {
            return;
        }

        double roundedX = Math.Round(x, 2);
        double roundedZ = Math.Round(z, 2);
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"Relay '{doc.Relays[index].InputKey}' を移動",
            draft =>
            {
                if (0 <= index && index < draft.Relays.Count)
                {
                    JunctionRelayDefinition r = draft.Relays[index];
                    draft.Relays[index] = r with { Pose = r.Pose with { X = roundedX, Z = roundedZ } };
                }
            },
            $"JunctionTemplate.{TemplateKey}.RelayDrag.{index}");
    }

    private void HookCommit<T>(BindableReactiveProperty<T> prop, Action commit)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncing)
            {
                bool prev = IsCommitting;
                IsCommitting = true;
                try
                {
                    commit();
                }
                finally
                {
                    IsCommitting = prev;
                }
            }
        }).AddTo(Disposables);
    }

    private void SyncFromModel()
    {
        bool prevSync = IsSyncing;
        bool prevUpdate = IsUpdatingLists;
        IsSyncing = true;
        IsUpdatingLists = true;
        try
        {
            int prevPortIdx = SelectedPort.Value?.Index ?? -1;
            int prevRelayIdx = SelectedRelay.Value?.Index ?? -1;
            int prevPathIdx = SelectedPath.Value?.Index ?? -1;
            int prevCurveIdx = SelectedCurve.Value?.Index ?? -1;
            int prevStaticIdx = SelectedStaticProp.Value?.Index ?? -1;

            WorldProject? project = Workspace.CurrentProject.Value;
            JunctionTemplateDocument? doc = GetDocument();
            if (project is null || doc is null)
            {
                Ports.Clear();
                Relays.Clear();
                Paths.Clear();
                Curves.Clear();
                StaticProps.Clear();
                CanvasVersion.Value++;
                return;
            }

            RelativePath.Value = doc.RelativePath;
            string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
            bool isProtected = project.IsProtected(normalizedRel);
            IsProtected.Value = isProtected;
            IsEditable.Value = !isProtected;
            HasWarningBanner.Value = isProtected;
            WarningBannerText.Value = isProtected
                ? $"'{normalizedRel}' は <editor-generated> パース失敗のため上書き保護されています。保護解除まで GUI 編集はできません。"
                : string.Empty;

            UserCode.Value = doc.UserCode ?? string.Empty;

            List<string> layoutKeys = project.CollectLaneLayoutKeys();
            List<string> csKeys = project.CollectCrossSectionKeys();
            List<string> modelKeys = project.CollectModelKeys(sort: true);
            List<string> portKeys = JunctionAnchorUtilities.EnumerateAvailablePortKeys(doc)
                .Select(static p => p.PortKey)
                .ToList();
            List<string> trafficGroupKeys = project.CollectTrafficGroupKeys();
            foreach (JunctionPathTemplateModel pathModel in doc.Paths)
            {
                if (!string.IsNullOrWhiteSpace(pathModel.AllowedTrafficGroupKey)
                    && !trafficGroupKeys.Contains(pathModel.AllowedTrafficGroupKey, StringComparer.Ordinal))
                {
                    trafficGroupKeys.Add(pathModel.AllowedTrafficGroupKey);
                }
            }

            ObservableCollectionSync.SyncStrings(AvailableLaneLayoutKeys, layoutKeys, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailableCrossSectionKeys, csKeys, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailableModelKeys, modelKeys, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailablePortKeys, portKeys, deferOnUiThread: IsCommitting);
            ObservableCollectionSync.SyncStrings(AvailableTrafficGroupKeys, trafficGroupKeys, deferOnUiThread: IsCommitting);

            Ports.Clear();
            for (int i = 0; i < doc.Ports.Count; i++)
            {
                JunctionPortDefinition p = doc.Ports[i];
                Ports.Add(new JunctionPortRow(i, p.Key, p.LayoutKey, $"{p.Key} ({p.LayoutKey}) @ ({p.Pose.X:0.#}, {p.Pose.Z:0.#}) ry={p.Pose.RotationY:0.#}°"));
            }

            Relays.Clear();
            for (int i = 0; i < doc.Relays.Count; i++)
            {
                JunctionRelayDefinition r = doc.Relays[i];
                Relays.Add(new JunctionRelayRow(i, r.InputKey, r.OutputKey, r.LayoutKey, $"{r.InputKey}->{r.OutputKey} ({r.LayoutKey}) @ ({r.Pose.X:0.#}, {r.Pose.Z:0.#})"));
            }

            Paths.Clear();
            for (int i = 0; i < doc.Paths.Count; i++)
            {
                JunctionPathTemplateModel w = doc.Paths[i];
                string traffic = !string.IsNullOrWhiteSpace(w.AllowedTrafficGroupKey) ? $" [{w.AllowedTrafficGroupKey}]" : string.Empty;
                string td = w.TrafficDensityFactor.HasValue ? $" td={w.TrafficDensityFactor.Value:0.##}" : string.Empty;
                Paths.Add(new JunctionPathRow(i, w.Key, $"{w.Key}: {w.FromPortKey}[{w.FromPinIndex}]->{w.ToPortKey}[{w.ToPinIndex}]{traffic}{td}"));
            }

            Curves.Clear();
            for (int i = 0; i < doc.Curves.Count; i++)
            {
                JunctionCurveTemplateModel c = doc.Curves[i];
                string org = c.Origin.Kind == JunctionCurveOriginKind.PortPinRelative
                    ? $"{c.Origin.PortKey}[{c.Origin.PinIndex}]"
                    : $"({c.Origin.Pose.X:0.#},{c.Origin.Pose.Z:0.#})";
                Curves.Add(new JunctionCurveRow(i, c.Key, $"{c.Key}: {org} ({c.Segments.Count}seg/{c.Extrusions.Count}ext)"));
            }

            StaticProps.Clear();
            for (int i = 0; i < doc.Props.Count; i++)
            {
                JunctionStaticPropPlacement sp = doc.Props[i];
                StaticProps.Add(new JunctionStaticPropRow(i, $"{sp.ModelKey} ({sp.Pose.X:0.#}, {sp.Pose.Y:0.#}, {sp.Pose.Z:0.#}) ry={sp.Pose.RotationY:0.#}°"));
            }

            SelectedPort.Value = 0 <= prevPortIdx && prevPortIdx < Ports.Count ? Ports[prevPortIdx] : Ports.FirstOrDefault();
            SelectedRelay.Value = 0 <= prevRelayIdx && prevRelayIdx < Relays.Count ? Relays[prevRelayIdx] : Relays.FirstOrDefault();
            SelectedPath.Value = 0 <= prevPathIdx && prevPathIdx < Paths.Count ? Paths[prevPathIdx] : Paths.FirstOrDefault();
            SelectedCurve.Value = 0 <= prevCurveIdx && prevCurveIdx < Curves.Count ? Curves[prevCurveIdx] : Curves.FirstOrDefault();
            SelectedStaticProp.Value = 0 <= prevStaticIdx && prevStaticIdx < StaticProps.Count ? StaticProps[prevStaticIdx] : StaticProps.FirstOrDefault();

            SyncPortInspector();
            SyncRelayInspector();
            SyncPathInspector();
            SyncCurveInspector();
            SyncStaticPropInspector();

            CanvasVersion.Value++;
        }
        finally
        {
            IsUpdatingLists = prevUpdate;
            IsSyncing = prevSync;
        }
    }

    private void SyncPortInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionTemplateDocument? doc = GetDocument();
            JunctionPortRow? row = SelectedPort.Value;
            if (doc is null || row is null || row.Index < 0 || doc.Ports.Count <= row.Index)
            {
                HasSelectedPort.Value = false;
                return;
            }

            HasSelectedPort.Value = true;
            JunctionPortDefinition p = doc.Ports[row.Index];
            PortKey.Value = p.Key;
            PortLayoutKey.Value = p.LayoutKey;
            PortX.Value = (decimal)p.Pose.X;
            PortY.Value = (decimal)p.Pose.Y;
            PortZ.Value = (decimal)p.Pose.Z;
            PortRotX.Value = (decimal)p.Pose.RotationX;
            PortRotY.Value = (decimal)p.Pose.RotationY;
            PortRotZ.Value = (decimal)p.Pose.RotationZ;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }

    private void SyncRelayInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionTemplateDocument? doc = GetDocument();
            JunctionRelayRow? row = SelectedRelay.Value;
            if (doc is null || row is null || row.Index < 0 || doc.Relays.Count <= row.Index)
            {
                HasSelectedRelay.Value = false;
                return;
            }

            HasSelectedRelay.Value = true;
            JunctionRelayDefinition r = doc.Relays[row.Index];
            RelayInputKey.Value = r.InputKey;
            RelayOutputKey.Value = r.OutputKey;
            RelayLayoutKey.Value = r.LayoutKey;
            RelayX.Value = (decimal)r.Pose.X;
            RelayY.Value = (decimal)r.Pose.Y;
            RelayZ.Value = (decimal)r.Pose.Z;
            RelayRotX.Value = (decimal)r.Pose.RotationX;
            RelayRotY.Value = (decimal)r.Pose.RotationY;
            RelayRotZ.Value = (decimal)r.Pose.RotationZ;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }

    private void SyncStaticPropInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionTemplateDocument? doc = GetDocument();
            JunctionStaticPropRow? row = SelectedStaticProp.Value;
            if (doc is null || row is null || row.Index < 0 || doc.Props.Count <= row.Index)
            {
                HasSelectedStaticProp.Value = false;
                return;
            }

            HasSelectedStaticProp.Value = true;
            JunctionStaticPropPlacement sp = doc.Props[row.Index];
            StaticPropModelKey.Value = sp.ModelKey;
            StaticPropX.Value = (decimal)sp.Pose.X;
            StaticPropY.Value = (decimal)sp.Pose.Y;
            StaticPropZ.Value = (decimal)sp.Pose.Z;
            StaticPropRotX.Value = (decimal)sp.Pose.RotationX;
            StaticPropRotY.Value = (decimal)sp.Pose.RotationY;
            StaticPropRotZ.Value = (decimal)sp.Pose.RotationZ;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }

    // ---- Ports CRUD ----

    private void AddPort()
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        string defaultLayout = AvailableLaneLayoutKeys.FirstOrDefault() ?? string.Empty;
        string newKey = GenerateUniqueKey("P", doc.Ports.Select(p => p.Key));
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"ポート '{newKey}' を追加",
            draft => draft.Ports.Add(new JunctionPortDefinition(newKey, defaultLayout, new PoseDegreesModel(0, 0, 12, 0, 0, 0))));
        SelectPortIndex(Ports.Count - 1);
    }

    private void RemoveSelectedPort()
    {
        JunctionPortRow? row = SelectedPort.Value;
        if (row is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"ポート '{row.Key}' を削除",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Ports.Count)
                {
                    draft.Ports.RemoveAt(row.Index);
                }
            });
    }

    private void MoveSelectedPort(int delta)
    {
        JunctionPortRow? row = SelectedPort.Value;
        if (row is null)
        {
            return;
        }

        JunctionTemplateDocument? doc = GetDocument();
        int nextIdx = row.Index + delta;
        if (doc is null || row.Index < 0 || doc.Ports.Count <= row.Index || nextIdx < 0 || doc.Ports.Count <= nextIdx)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"ポート '{row.Key}' の順序を変更",
            draft =>
            {
                JunctionPortDefinition item = draft.Ports[row.Index];
                draft.Ports.RemoveAt(row.Index);
                draft.Ports.Insert(nextIdx, item);
            });
        SelectPortIndex(nextIdx);
    }

    private void CommitSelectedPort()
    {
        JunctionPortRow? row = SelectedPort.Value;
        if (row is null || PortLayoutKey.Value is null)
        {
            return;
        }

        string key = (PortKey.Value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        string layout = PortLayoutKey.Value.Trim();
        PoseDegreesModel pose = new(
            (double)(PortX.Value ?? 0m),
            (double)(PortY.Value ?? 0m),
            (double)(PortZ.Value ?? 0m),
            (double)(PortRotX.Value ?? 0m),
            (double)(PortRotY.Value ?? 0m),
            (double)(PortRotZ.Value ?? 0m));

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"ポート '{key}' を編集",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Ports.Count)
                {
                    draft.Ports[row.Index] = new JunctionPortDefinition(key, layout, pose);
                }
            },
            $"JunctionTemplate.{TemplateKey}.Port.{row.Index}");
    }

    // ---- Relays CRUD ----

    private void AddRelay()
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        string layout = AvailableLaneLayoutKeys.FirstOrDefault() ?? string.Empty;
        string baseKey = GenerateUniqueKey("Relay", doc.Relays.Select(r => r.InputKey.Replace("In", string.Empty, StringComparison.Ordinal)));
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"Relay '{baseKey}' を追加",
            draft => draft.Relays.Add(new JunctionRelayDefinition($"{baseKey}In", $"{baseKey}Out", layout, new PoseDegreesModel(0, 0, 8, 0, 15, 0))));
        SelectRelayIndex(Relays.Count - 1);
    }

    private void RemoveSelectedRelay()
    {
        JunctionRelayRow? row = SelectedRelay.Value;
        if (row is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"Relay '{row.InputKey}' を削除",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Relays.Count)
                {
                    draft.Relays.RemoveAt(row.Index);
                }
            });
    }

    private void CommitSelectedRelay()
    {
        JunctionRelayRow? row = SelectedRelay.Value;
        if (row is null || RelayLayoutKey.Value is null)
        {
            return;
        }

        string inKey = (RelayInputKey.Value ?? string.Empty).Trim();
        string outKey = (RelayOutputKey.Value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(inKey) || string.IsNullOrEmpty(outKey))
        {
            return;
        }

        string layout = RelayLayoutKey.Value.Trim();
        PoseDegreesModel pose = new(
            (double)(RelayX.Value ?? 0m),
            (double)(RelayY.Value ?? 0m),
            (double)(RelayZ.Value ?? 0m),
            (double)(RelayRotX.Value ?? 0m),
            (double)(RelayRotY.Value ?? 0m),
            (double)(RelayRotZ.Value ?? 0m));

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"Relay '{inKey}' を編集",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Relays.Count)
                {
                    draft.Relays[row.Index] = new JunctionRelayDefinition(inKey, outKey, layout, pose);
                }
            },
            $"JunctionTemplate.{TemplateKey}.Relay.{row.Index}");
    }

    // ---- Static Props CRUD ----

    private void AddStaticProp()
    {
        string defaultModel = AvailableModelKeys.FirstOrDefault() ?? string.Empty;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            "プロップ (単発) を追加",
            draft => draft.Props.Add(new JunctionStaticPropPlacement(defaultModel, PoseDegreesModel.Identity)));
        SelectedStaticProp.Value = StaticProps.LastOrDefault();
    }

    private void RemoveSelectedStaticProp()
    {
        JunctionStaticPropRow? row = SelectedStaticProp.Value;
        if (row is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            "プロップ (単発) を削除",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Props.Count)
                {
                    draft.Props.RemoveAt(row.Index);
                }
            });
    }

    private void MoveSelectedRelay(int delta)
    {
        JunctionRelayRow? row = SelectedRelay.Value;
        if (row is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            static doc => doc.Relays,
            row.Index,
            delta,
            "進路中継点の順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < Relays.Count)
        {
            SelectedRelay.Value = Relays[nextIdx];
        }
    }

    private void MoveSelectedStaticProp(int delta)
    {
        JunctionStaticPropRow? row = SelectedStaticProp.Value;
        if (row is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            static doc => doc.Props,
            row.Index,
            delta,
            "プロップ (単発) の順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < StaticProps.Count)
        {
            SelectedStaticProp.Value = StaticProps[nextIdx];
        }
    }

    private bool TryMoveTemplateListItem<TItem>(
        Func<JunctionTemplateDocument, List<TItem>?> listSelector,
        int index,
        int delta,
        string description,
        out int nextIdx)
    {
        nextIdx = index + delta;
        JunctionTemplateDocument? doc = GetDocument();
        List<TItem>? currentList = doc is not null ? listSelector(doc) : null;
        if (currentList is null
            || index < 0
            || currentList.Count <= index
            || nextIdx < 0
            || currentList.Count <= nextIdx)
        {
            return false;
        }

        int targetIdx = nextIdx;
        return Workspace.MutateJunctionTemplate(
            TemplateKey,
            description,
            draft =>
            {
                List<TItem>? list = listSelector(draft);
                if (list is null || index < 0 || list.Count <= index || targetIdx < 0 || list.Count <= targetIdx)
                {
                    return;
                }

                TItem item = list[index];
                list.RemoveAt(index);
                list.Insert(targetIdx, item);
            });
    }

    private void CommitSelectedStaticProp()
    {
        JunctionStaticPropRow? row = SelectedStaticProp.Value;
        if (row is null || StaticPropModelKey.Value is null)
        {
            return;
        }

        JunctionStaticPropPlacement updated = new(
            StaticPropModelKey.Value.Trim(),
            new PoseDegreesModel(
                (double)(StaticPropX.Value ?? 0m),
                (double)(StaticPropY.Value ?? 0m),
                (double)(StaticPropZ.Value ?? 0m),
                (double)(StaticPropRotX.Value ?? 0m),
                (double)(StaticPropRotY.Value ?? 0m),
                (double)(StaticPropRotZ.Value ?? 0m)));

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            "プロップ (単発) を編集",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Props.Count)
                {
                    draft.Props[row.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.StaticProp.{row.Index}");
    }

    private void CommitUserCode()
    {
        string? nextCode = string.IsNullOrEmpty(UserCode.Value) ? null : UserCode.Value;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"JunctionTemplate '{TemplateKey}' の <user-code> を編集",
            draft => draft.UserCode = nextCode,
            $"JunctionTemplate.{TemplateKey}.UserCode");
    }

    private static AnchoredDistance BuildAnchoredDistance(string anchorOption, decimal? offset)
    {
        return CurveRulesEditorViewModel.BuildAnchoredDistance(anchorOption, offset);
    }

    private static string GenerateUniqueKey(string prefix, IEnumerable<string> existing)
    {
        return UniqueKeyUtilities.GenerateNumberedKey(prefix, existing);
    }
}
