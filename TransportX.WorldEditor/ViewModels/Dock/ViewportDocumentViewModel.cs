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
/// Document ViewModel representing the primary 3D Direct3D 11 world viewport with tool, snap,
/// layer, and camera controls.
/// </summary>
public sealed class ViewportDocumentViewModel : EditorDocumentBase
{
    private bool IsSyncingFlags;

    public WorldWorkspaceService Workspace { get; }

    public ObservableCollection<string> AvailableModelKeys { get; } = new();
    public ObservableCollection<string> AvailableSplineTemplateKeys { get; } = new();
    public ObservableCollection<string> AvailableJunctionTemplateKeys { get; } = new();
    public ObservableCollection<CameraBookmarkModel> CameraBookmarks { get; } = new();

    public IReadOnlyList<double> GridSnapOptions { get; } = [0.0, 0.1, 0.5, 1.0, 5.0];
    public IReadOnlyList<double> AngleSnapOptions { get; } = [0.0, 5.0, 15.0, 45.0, 90.0];

    public BindableReactiveProperty<bool> ShowNormalLayer { get; }
    public BindableReactiveProperty<bool> ShowCollidersLayer { get; }
    public BindableReactiveProperty<bool> ShowNetworkLayer { get; }
    public BindableReactiveProperty<bool> ShowChunkGridLayer { get; }
    public BindableReactiveProperty<bool> ShowGizmosLayer { get; }
    public BindableReactiveProperty<bool> ShowAnchorsLayer { get; }
    public BindableReactiveProperty<bool> ShowTrafficLayer { get; }
    public BindableReactiveProperty<string> ActiveToolHint { get; }

    public BindableReactiveProperty<decimal?> JumpChunkX { get; }
    public BindableReactiveProperty<decimal?> JumpChunkZ { get; }
    public BindableReactiveProperty<int> SelectedBookmarkIndex { get; }
    public BindableReactiveProperty<string> NewBookmarkName { get; }
    public BindableReactiveProperty<bool> IsVerificationMode { get; }
    public BindableReactiveProperty<bool> IsVerificationStarting { get; }
    public BindableReactiveProperty<string> VerificationBannerText { get; }

    public BindableReactiveProperty<bool> IsSelectToolActive { get; }
    public BindableReactiveProperty<bool> IsTranslateToolActive { get; }
    public BindableReactiveProperty<bool> IsRotateToolActive { get; }
    public BindableReactiveProperty<bool> IsPlacePropToolActive { get; }
    public BindableReactiveProperty<bool> IsPlaceSplineToolActive { get; }
    public BindableReactiveProperty<bool> IsPlaceJunctionToolActive { get; }
    public BindableReactiveProperty<bool> IsAnyPlacementModeActive { get; }
    public BindableReactiveProperty<string> ActivePlacementTitle { get; }
    public BindableReactiveProperty<bool> IsConnectPortToolActive { get; }
    public BindableReactiveProperty<bool> CanTransformSelected { get; }
    public BindableReactiveProperty<string> TransformDisabledReason { get; }

    public ReactiveCommand<Unit> SelectToolCommand { get; }
    public ReactiveCommand<Unit> TranslateToolCommand { get; }
    public ReactiveCommand<Unit> RotateToolCommand { get; }
    public ReactiveCommand<Unit> PlacePropToolCommand { get; }
    public ReactiveCommand<Unit> PlaceSplineToolCommand { get; }
    public ReactiveCommand<Unit> PlaceJunctionToolCommand { get; }
    public ReactiveCommand<Unit> ConnectPortToolCommand { get; }
    public ReactiveCommand<Unit> PlacePropAtCameraCommand { get; }
    public ReactiveCommand<Unit> PlaceBackgroundCommand { get; }
    public ReactiveCommand<Unit> PlaceSplineAtCameraCommand { get; }
    public ReactiveCommand<Unit> PlaceJunctionAtCameraCommand { get; }
    public ReactiveCommand<Unit> FocusSelectedCommand { get; }
    public ReactiveCommand<Unit> JumpToChunkCommand { get; }
    public ReactiveCommand<Unit> AddBookmarkCommand { get; }
    public ReactiveCommand<Unit> JumpToBookmarkCommand { get; }
    public ReactiveCommand<Unit> RemoveBookmarkCommand { get; }
    public ReactiveCommand<Unit> StartVerificationCommand { get; }
    public ReactiveCommand<Unit> CancelVerificationStartCommand { get; }
    public ReactiveCommand<Unit> StopVerificationCommand { get; }

    public ViewportDocumentViewModel(WorldWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;

        ShowNormalLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowCollidersLayer = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ShowNetworkLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowChunkGridLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowGizmosLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowAnchorsLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ShowTrafficLayer = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        ActiveToolHint = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        JumpChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        JumpChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        SelectedBookmarkIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        NewBookmarkName = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        IsVerificationMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsVerificationStarting = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        VerificationBannerText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        IsSelectToolActive = new BindableReactiveProperty<bool>(true).AddTo(Disposables);
        IsTranslateToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsRotateToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsPlacePropToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsPlaceSplineToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsPlaceJunctionToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsAnyPlacementModeActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ActivePlacementTitle = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        IsConnectPortToolActive = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        CanTransformSelected = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        TransformDisabledReason = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);

        SelectToolCommand = new ReactiveCommand<Unit>(u => Workspace.ActiveToolMode.Value = EditorToolMode.Select).AddTo(Disposables);
        TranslateToolCommand = new ReactiveCommand<Unit>(u => ActivateTransformTool(EditorToolMode.Translate)).AddTo(Disposables);
        RotateToolCommand = new ReactiveCommand<Unit>(u => ActivateTransformTool(EditorToolMode.Rotate)).AddTo(Disposables);
        PlacePropToolCommand = new ReactiveCommand<Unit>(u => Workspace.StartPlacementMode(EditorToolMode.PlaceProp)).AddTo(Disposables);
        PlaceSplineToolCommand = new ReactiveCommand<Unit>(u => Workspace.StartPlacementMode(EditorToolMode.PlaceSpline)).AddTo(Disposables);
        PlaceJunctionToolCommand = new ReactiveCommand<Unit>(u => Workspace.StartPlacementMode(EditorToolMode.PlaceJunction)).AddTo(Disposables);
        ConnectPortToolCommand = new ReactiveCommand<Unit>(u => Workspace.ActiveToolMode.Value = EditorToolMode.ConnectPort).AddTo(Disposables);

        PlacePropAtCameraCommand = new ReactiveCommand<Unit>(u => PlacePropNearDefaultLocation()).AddTo(Disposables);
        PlaceBackgroundCommand = new ReactiveCommand<Unit>(u => PlaceBackgroundFromToolbar()).AddTo(Disposables);
        PlaceSplineAtCameraCommand = new ReactiveCommand<Unit>(u => PlaceSplineNearDefaultLocation()).AddTo(Disposables);
        PlaceJunctionAtCameraCommand = new ReactiveCommand<Unit>(u => PlaceJunctionNearDefaultLocation()).AddTo(Disposables);
        FocusSelectedCommand = new ReactiveCommand<Unit>(u => Workspace.RequestFocusSelectedOrDefault()).AddTo(Disposables);
        JumpToChunkCommand = new ReactiveCommand<Unit>(u =>
        {
            int cx = (int)(JumpChunkX.Value ?? 0m);
            int cz = (int)(JumpChunkZ.Value ?? 0m);
            Workspace.RequestJumpToChunk(cx, cz);
        }).AddTo(Disposables);
        AddBookmarkCommand = new ReactiveCommand<Unit>(u =>
        {
            if (Workspace.AddCameraBookmark(NewBookmarkName.Value))
            {
                NewBookmarkName.Value = string.Empty;
                if (0 < CameraBookmarks.Count)
                {
                    SelectedBookmarkIndex.Value = CameraBookmarks.Count - 1;
                }
            }
        }).AddTo(Disposables);
        JumpToBookmarkCommand = new ReactiveCommand<Unit>(u =>
        {
            Workspace.JumpToCameraBookmark(SelectedBookmarkIndex.Value);
        }).AddTo(Disposables);
        RemoveBookmarkCommand = new ReactiveCommand<Unit>(u =>
        {
            Workspace.RemoveCameraBookmark(SelectedBookmarkIndex.Value);
        }).AddTo(Disposables);
        StartVerificationCommand = new ReactiveCommand<Unit>(u =>
        {
            Workspace.RequestStartScriptVerification();
        }).AddTo(Disposables);
        CancelVerificationStartCommand = new ReactiveCommand<Unit>(u =>
        {
            Workspace.RequestCancelVerificationStart();
        }).AddTo(Disposables);
        StopVerificationCommand = new ReactiveCommand<Unit>(u =>
        {
            Workspace.RequestStopScriptVerification();
        }).AddTo(Disposables);

        Title = "3D ワールドビュー";
        BindDirtyTitle(
            Workspace,
            "3D ワールドビュー",
            (_, target) => target.Kind is WorldFileKind.WorldCsx or WorldFileKind.EditorCsx or WorldFileKind.EditorJson);

        ShowNormalLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowCollidersLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowNetworkLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowChunkGridLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowGizmosLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowAnchorsLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);
        ShowTrafficLayer.Skip(1).Subscribe(_ => PushOverlayFlags()).AddTo(Disposables);

        Workspace.OverlayFlags.Subscribe(_ => PullOverlayFlags()).AddTo(Disposables);
        Workspace.ActiveToolMode.Subscribe(_ =>
        {
            SyncToolModeStates();
            UpdateActiveToolHint();
        }).AddTo(Disposables);
        Workspace.PendingConnectSourcePort.Subscribe(_ => UpdateActiveToolHint()).AddTo(Disposables);
        Workspace.SelectedPropId.Subscribe(_ => UpdateTransformAvailability()).AddTo(Disposables);
        Workspace.SelectedSplineId.Subscribe(_ => UpdateTransformAvailability()).AddTo(Disposables);
        Workspace.SelectedJunctionId.Subscribe(_ => UpdateTransformAvailability()).AddTo(Disposables);
        Workspace.SelectedBackgroundModelIndex.Subscribe(_ => UpdateTransformAvailability()).AddTo(Disposables);
        Workspace.ActiveRenderMode.Subscribe(mode =>
        {
            IsVerificationMode.Value = mode == EditorRenderMode.ScriptVerification;
            UpdateTransformAvailability();
            UpdateActiveToolHint();
        }).AddTo(Disposables);
        Workspace.IsVerificationStarting.Subscribe(starting =>
        {
            IsVerificationStarting.Value = starting;
        }).AddTo(Disposables);
        Workspace.VerificationSummaryText.Subscribe(summary =>
        {
            VerificationBannerText.Value = summary;
        }).AddTo(Disposables);
        Workspace.ProjectRevision.Subscribe(_ =>
        {
            RebuildCatalogKeys();
            UpdateTransformAvailability();
        }).AddTo(Disposables);
        RebuildCatalogKeys();
        SyncToolModeStates();
        UpdateTransformAvailability();
        UpdateActiveToolHint();
    }

    private void ActivateTransformTool(EditorToolMode mode)
    {
        UpdateTransformAvailability();
        if (!CanTransformSelected.Value)
        {
            Workspace.LastStatusMessage.Value = TransformDisabledReason.Value;
            SyncToolModeStates();
            return;
        }

        Workspace.ActiveToolMode.Value = mode;
    }

    private void SyncToolModeStates()
    {
        EditorToolMode mode = Workspace.ActiveToolMode.Value;
        IsSelectToolActive.Value = mode == EditorToolMode.Select;
        IsTranslateToolActive.Value = mode == EditorToolMode.Translate;
        IsRotateToolActive.Value = mode == EditorToolMode.Rotate;
        IsPlacePropToolActive.Value = mode == EditorToolMode.PlaceProp;
        IsPlaceSplineToolActive.Value = mode == EditorToolMode.PlaceSpline;
        IsPlaceJunctionToolActive.Value = mode == EditorToolMode.PlaceJunction;
        IsAnyPlacementModeActive.Value = mode == EditorToolMode.PlaceProp
            || mode == EditorToolMode.PlaceSpline
            || mode == EditorToolMode.PlaceJunction;
        ActivePlacementTitle.Value = mode switch
        {
            EditorToolMode.PlaceProp => "プロップ配置モード",
            EditorToolMode.PlaceSpline => "スプライン配置モード",
            EditorToolMode.PlaceJunction => "ジャンクション配置モード",
            _ => string.Empty,
        };
        IsConnectPortToolActive.Value = mode == EditorToolMode.ConnectPort;
    }

    private void UpdateTransformAvailability()
    {
        (bool canTransform, string reason, _) = EvaluateTransformAvailability();
        CanTransformSelected.Value = canTransform;
        TransformDisabledReason.Value = reason;

        if (!canTransform
            && (Workspace.ActiveToolMode.Value == EditorToolMode.Translate
                || Workspace.ActiveToolMode.Value == EditorToolMode.Rotate))
        {
            Workspace.ActiveToolMode.Value = EditorToolMode.Select;
            Workspace.LastStatusMessage.Value = reason;
        }

        UpdateActiveToolHint();
    }

    private (bool CanTransform, string Reason, bool IsConnectedSelected) EvaluateTransformAvailability()
    {
        if (Workspace.ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
        {
            return (false, "スクリプト検証モード中は移動・回転ツールを使用できません。", false);
        }

        string? propId = Workspace.SelectedPropId.Value;
        if (!string.IsNullOrEmpty(propId) && Workspace.FindProp(propId) is not null)
        {
            return (true, "選択中のプロップを 3D ギズモで移動・回転します。", false);
        }

        string? splineId = Workspace.SelectedSplineId.Value;
        if (!string.IsNullOrEmpty(splineId) && Workspace.FindSpline(splineId) is SplinePlacementNode spline)
        {
            if (spline.Origin.Kind == SplineOriginKind.ChunkPose)
            {
                return (true, "選択中の独立スプライン起点を 3D ギズモで移動・回転します。", false);
            }

            return (false, "延長済みスプラインは接続元端子に拘束されているため移動・回転できません。", true);
        }

        string? junctionId = Workspace.SelectedJunctionId.Value;
        if (!string.IsNullOrEmpty(junctionId) && Workspace.FindJunction(junctionId) is JunctionPlacementNode junction)
        {
            if (junction.Origin.Kind == JunctionOriginKind.ChunkPose)
            {
                return (true, "選択中の独立ジャンクションを 3D ギズモで移動・回転します。", false);
            }

            return (false, "延長済みジャンクションは接続元端子に拘束されているため移動・回転できません。", true);
        }

        if (0 <= Workspace.SelectedBackgroundModelIndex.Value)
        {
            return (false, "背景モデルは移動・回転できません。", false);
        }

        return (false, "移動・回転する要素 (プロップ、または独立配置のスプライン / ジャンクション) を選択してください。", false);
    }

    private void UpdateActiveToolHint()
    {
        if (Workspace.ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
        {
            ActiveToolHint.Value = "スクリプト検証モード: 右ドラッグ+WASD/QE: 視点移動 | 中ドラッグ: パン | ホイール: ズーム | Esc: 編集モードへ戻る";
            return;
        }

        EditorToolMode mode = Workspace.ActiveToolMode.Value;
        PortReferenceModel? pending = Workspace.PendingConnectSourcePort.Value;
        (_, _, bool isConnectedSelected) = EvaluateTransformAvailability();
        ActiveToolHint.Value = mode switch
        {
            EditorToolMode.Translate =>
                "モード: 移動 (3D ギズモの軸矢印をドラッグして位置を変更 / Escで選択モードへ戻る)",
            EditorToolMode.Rotate =>
                "モード: 回転 (3D ギズモの Y軸リングをドラッグして回転を変更 / Escで選択モードへ戻る)",
            EditorToolMode.PlaceProp =>
                "モード: プロップ配置 (地面左クリックで配置 / Escで選択モードへ戻る)",
            EditorToolMode.PlaceSpline =>
                "モード: スプライン配置 (地面クリックで新規配置 / 空き終端・進路端子クリックで延長 / Escで解除)",
            EditorToolMode.PlaceJunction =>
                "モード: ジャンクション配置 (地面クリックで新規配置 / 空き終端・互換進路端子クリックで延長 / Escで解除)",
            EditorToolMode.ConnectPort => pending is null
                ? "モード: 端子接続 (1回目: 接続元の空き終端 / 進路端子をクリック / Escで解除)"
                : $"モード: 端子接続 (2回目: '{pending.ElementId}' と互換性のある接続先端子をクリック / Escで解除)",
            _ => isConnectedSelected
                ? "右ドラッグ+WASD/QE: 視点移動 | 延長済み要素は接続元に追従するため移動・回転不可"
                : "右ドラッグ+WASD/QE: 視点移動 | 中ドラッグ: パン | ホイール: ズーム | 左クリック: 選択/ギズモ | Del: 削除",
        };
    }

    private void PullOverlayFlags()
    {
        if (IsSyncingFlags)
        {
            return;
        }

        IsSyncingFlags = true;
        try
        {
            ViewportOverlayFlags flags = Workspace.OverlayFlags.Value;
            ShowNormalLayer.Value = flags.HasFlag(ViewportOverlayFlags.Normal);
            ShowCollidersLayer.Value = flags.HasFlag(ViewportOverlayFlags.Colliders);
            ShowNetworkLayer.Value = flags.HasFlag(ViewportOverlayFlags.Network);
            ShowChunkGridLayer.Value = flags.HasFlag(ViewportOverlayFlags.ChunkGrid);
            ShowGizmosLayer.Value = flags.HasFlag(ViewportOverlayFlags.Gizmos);
            ShowAnchorsLayer.Value = flags.HasFlag(ViewportOverlayFlags.Anchors);
            ShowTrafficLayer.Value = flags.HasFlag(ViewportOverlayFlags.Traffic);
        }
        finally
        {
            IsSyncingFlags = false;
        }
    }

    private void PushOverlayFlags()
    {
        if (IsSyncingFlags)
        {
            return;
        }

        IsSyncingFlags = true;
        try
        {
            ViewportOverlayFlags flags = ViewportOverlayFlags.None;
            if (ShowNormalLayer.Value)
            {
                flags |= ViewportOverlayFlags.Normal;
            }

            if (ShowCollidersLayer.Value)
            {
                flags |= ViewportOverlayFlags.Colliders;
            }

            if (ShowNetworkLayer.Value)
            {
                flags |= ViewportOverlayFlags.Network;
            }

            if (ShowChunkGridLayer.Value)
            {
                flags |= ViewportOverlayFlags.ChunkGrid;
            }

            if (ShowGizmosLayer.Value)
            {
                flags |= ViewportOverlayFlags.Gizmos;
            }

            if (ShowAnchorsLayer.Value)
            {
                flags |= ViewportOverlayFlags.Anchors;
            }

            if (ShowTrafficLayer.Value)
            {
                flags |= ViewportOverlayFlags.Traffic;
            }

            Workspace.OverlayFlags.Value = flags;
        }
        finally
        {
            IsSyncingFlags = false;
        }
    }

    private void RebuildCatalogKeys()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            AvailableModelKeys.Clear();
            AvailableSplineTemplateKeys.Clear();
            AvailableJunctionTemplateKeys.Clear();
            CameraBookmarks.Clear();
            SelectedBookmarkIndex.Value = -1;
            return;
        }

        SceneElementCreationHelper.CollectCatalogKeys(
            project,
            out List<string> nextModelKeys,
            out List<string> nextTemplateKeys,
            out List<string> nextJunctionKeys);

        ObservableCollectionSync.SyncStrings(AvailableModelKeys, nextModelKeys);
        ObservableCollectionSync.SyncStrings(AvailableSplineTemplateKeys, nextTemplateKeys);
        ObservableCollectionSync.SyncStrings(AvailableJunctionTemplateKeys, nextJunctionKeys);

        if (string.IsNullOrWhiteSpace(Workspace.PlacementModelKey.Value) && 0 < AvailableModelKeys.Count)
        {
            Workspace.PlacementModelKey.Value = AvailableModelKeys[0];
        }

        if (string.IsNullOrWhiteSpace(Workspace.PlacementSplineTemplateKey.Value) && 0 < AvailableSplineTemplateKeys.Count)
        {
            Workspace.PlacementSplineTemplateKey.Value = AvailableSplineTemplateKeys[0];
        }

        if (string.IsNullOrWhiteSpace(Workspace.PlacementJunctionTemplateKey.Value) && 0 < AvailableJunctionTemplateKeys.Count)
        {
            Workspace.PlacementJunctionTemplateKey.Value = AvailableJunctionTemplateKeys[0];
        }

        SyncCameraBookmarks(project.Sidecar.CameraBookmarks);
    }

    private void SyncCameraBookmarks(IReadOnlyList<CameraBookmarkModel> next)
    {
        if (!CameraBookmarks.SequenceEqual(next))
        {
            int previousIndex = SelectedBookmarkIndex.Value;
            CameraBookmarks.Clear();
            foreach (CameraBookmarkModel bookmark in next)
            {
                CameraBookmarks.Add(bookmark);
            }

            if (CameraBookmarks.Count == 0)
            {
                SelectedBookmarkIndex.Value = -1;
            }
            else if (previousIndex < 0)
            {
                SelectedBookmarkIndex.Value = 0;
            }
            else if (CameraBookmarks.Count <= previousIndex)
            {
                SelectedBookmarkIndex.Value = CameraBookmarks.Count - 1;
            }
            else
            {
                SelectedBookmarkIndex.Value = previousIndex;
            }
        }
    }

    private void PlaceSplineNearDefaultLocation()
    {
        SceneElementCreationHelper.PlaceDefaultSpline(
            Workspace,
            (int)(JumpChunkX.Value ?? 0m),
            (int)(JumpChunkZ.Value ?? 0m),
            AvailableSplineTemplateKeys);
    }

    private void PlaceJunctionNearDefaultLocation()
    {
        SceneElementCreationHelper.PlaceDefaultJunction(
            Workspace,
            (int)(JumpChunkX.Value ?? 0m),
            (int)(JumpChunkZ.Value ?? 0m),
            AvailableJunctionTemplateKeys,
            requireExplicitTemplate: true);
    }

    private void PlacePropNearDefaultLocation()
    {
        SceneElementCreationHelper.PlaceDefaultProp(
            Workspace,
            (int)(JumpChunkX.Value ?? 0m),
            (int)(JumpChunkZ.Value ?? 0m),
            AvailableModelKeys,
            allowPlaceholderFallback: false);
    }

    private void PlaceBackgroundFromToolbar()
    {
        SceneElementCreationHelper.PlaceDefaultBackground(
            Workspace,
            AvailableModelKeys,
            allowPlaceholderFallback: false);
    }
}

internal static class SceneElementCreationHelper
{
    public static void CollectCatalogKeys(
        WorldProject project,
        out List<string> modelKeys,
        out List<string> splineKeys,
        out List<string> junctionKeys)
    {
        modelKeys = project.CollectModelKeys();
        splineKeys = project.CollectSplineTemplateKeys();
        junctionKeys = project.CollectJunctionTemplateKeys();
    }

    public static void PlaceDefaultProp(
        WorldWorkspaceService workspace,
        int chunkX,
        int chunkZ,
        IReadOnlyList<string> availableModelKeys,
        bool allowPlaceholderFallback)
    {
        WorldProject? project = workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string key = workspace.PlacementModelKey.Value;
        if (string.IsNullOrWhiteSpace(key) && 0 < availableModelKeys.Count)
        {
            key = availableModelKeys[0];
            workspace.PlacementModelKey.Value = key;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            if (!allowPlaceholderFallback)
            {
                workspace.LastStatusMessage.Value = "配置できるモデルキーがありません (先に Models.txt へモデルを登録してください)。";
                return;
            }

            key = "DefaultProp";
        }

        WorldPoseDegreesModel pose = new(
            new ChunkIndexModel(chunkX, chunkZ),
            PoseDegreesModel.FromTranslation(125.0, 0.0, 125.0));
        workspace.AddPropPlacement(key, pose);
    }

    public static void PlaceDefaultBackground(
        WorldWorkspaceService workspace,
        IReadOnlyList<string> availableModelKeys,
        bool allowPlaceholderFallback)
    {
        WorldProject? project = workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string key = workspace.PlacementModelKey.Value;
        if (string.IsNullOrWhiteSpace(key) && 0 < availableModelKeys.Count)
        {
            key = availableModelKeys.FirstOrDefault(static k => string.Equals(k, "Background", StringComparison.OrdinalIgnoreCase))
                ?? availableModelKeys[0];
            workspace.PlacementModelKey.Value = key;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            if (!allowPlaceholderFallback)
            {
                workspace.LastStatusMessage.Value = "背景に配置できるモデルキーがありません (先に Models.txt へモデルを登録してください)。";
                return;
            }

            key = "Background";
        }

        workspace.AddBackgroundModel(key);
    }

    public static void PlaceDefaultSpline(
        WorldWorkspaceService workspace,
        int chunkX,
        int chunkZ,
        IReadOnlyList<string> availableSplineKeys)
    {
        WorldProject? project = workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string templateKey = workspace.PlacementSplineTemplateKey.Value;
        if (string.IsNullOrWhiteSpace(templateKey) && 0 < availableSplineKeys.Count)
        {
            templateKey = availableSplineKeys[0];
            workspace.PlacementSplineTemplateKey.Value = templateKey;
        }

        WorldPoseDegreesModel pose = new(
            new ChunkIndexModel(chunkX, chunkZ),
            PoseDegreesModel.FromTranslation(125.0, 0.0, 125.0));
        workspace.AddSplineAtChunkPose(templateKey, pose);
    }

    public static void PlaceDefaultJunction(
        WorldWorkspaceService workspace,
        int chunkX,
        int chunkZ,
        IReadOnlyList<string> availableJunctionKeys,
        bool requireExplicitTemplate)
    {
        WorldProject? project = workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        string templateKey = workspace.PlacementJunctionTemplateKey.Value;
        if (string.IsNullOrWhiteSpace(templateKey) && 0 < availableJunctionKeys.Count)
        {
            templateKey = availableJunctionKeys[0];
            workspace.PlacementJunctionTemplateKey.Value = templateKey;
        }

        if (requireExplicitTemplate && string.IsNullOrWhiteSpace(templateKey))
        {
            workspace.LastStatusMessage.Value = "配置できる JunctionTemplate がありません (先にジャンクションテンプレートを作成してください)。";
            return;
        }

        WorldPoseDegreesModel pose = new(
            new ChunkIndexModel(chunkX, chunkZ),
            PoseDegreesModel.FromTranslation(125.0, 0.0, 125.0));
        workspace.AddJunctionAtChunkPose(templateKey, pose);
    }
}
