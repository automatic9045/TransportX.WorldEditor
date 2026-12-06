using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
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
using TransportX.WorldEditor.Rendering.Verification;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Serialization.Lists;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Serialization.Xml;

namespace TransportX.WorldEditor.Services;

/// <summary>
/// Represents a single spline or junction template discovered inside a hand-written <c>.csx</c>
/// file during standalone template import.
/// </summary>
public sealed record StandaloneImportCandidate(
    bool IsJunction,
    string Key,
    SplineTemplateDocument? SplineDoc,
    JunctionTemplateDocument? JunctionDoc)
{
    public string KindLabel => IsJunction ? "ジャンクション" : "スプライン";
    public string DisplayLabel => $"[{KindLabel}] {Key}";
}

/// <summary>
/// Application-wide keyboard shortcuts routed cleanly from both Avalonia UI controls and the
/// native Win32 3D viewport child window.
/// </summary>
public enum EditorGlobalShortcut
{
    Save,
    SaveAll,
    NewWorld,
    OpenWorld,
    Undo,
    Redo,
    Verify,
    LaunchPlayer,
}

/// <summary>
/// Central state &amp; persistence coordinator for the currently opened <see cref="WorldProject"/>,
/// integrating <see cref="CommandHistory"/>, <see cref="WorldValidator"/>, and <see cref="WorldProjectStorage"/>.
/// </summary>
public sealed partial class WorldWorkspaceService : IDisposable
{
    private readonly CompositeDisposable Disposables = new();
    private readonly WorldFileWatcherService FileWatcher = new();
    private readonly object BackgroundCompileLock = new();
    private CancellationTokenSource? BackgroundCompileCts;
    private long BackgroundCompileGeneration;
    private bool SuppressDirtyTracking;
    private bool SuppressSelectionSync;
    private bool SuppressSidecarSync;

    public CommandHistory CommandHistory { get; } = new();

    public BindableReactiveProperty<WorldProject?> CurrentProject { get; }
    public BindableReactiveProperty<int> ProjectRevision { get; }
    public BindableReactiveProperty<IReadOnlyList<ParseDiagnostic>> ParseDiagnostics { get; }
    public BindableReactiveProperty<IReadOnlyList<ValidationIssue>> ValidationIssues { get; }
    public BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>> RuntimeErrors { get; }
    public BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>> VerificationErrors { get; }
    public BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>> BackgroundScriptDiagnostics { get; }
    public BindableReactiveProperty<bool> IsBackgroundCompiling { get; }
    public BindableReactiveProperty<bool> IsVerificationStarting { get; }
    public BindableReactiveProperty<EditorRenderMode> ActiveRenderMode { get; }
    public BindableReactiveProperty<string> VerificationSummaryText { get; }
    public BindableReactiveProperty<string> LastStatusMessage { get; }

    public bool EnableBackgroundScriptCompilation { get; set; } = true;
    public int BackgroundCompileDebounceMs { get; set; } = 800;
    public Action<Action>? UiThreadDispatcher { get; set; }
    internal TimeSpan FileWatcherSaveSuppressionDuration { get; set; } = TimeSpan.FromMilliseconds(1500);

    public BindableReactiveProperty<string?> SelectedPropId { get; }
    public BindableReactiveProperty<string?> SelectedSplineId { get; }
    public BindableReactiveProperty<string?> SelectedJunctionId { get; }
    public BindableReactiveProperty<int> SelectedBackgroundModelIndex { get; }
    public BindableReactiveProperty<EditorToolMode> ActiveToolMode { get; }
    public BindableReactiveProperty<string> PlacementModelKey { get; }
    public BindableReactiveProperty<string> PlacementSplineTemplateKey { get; }
    public BindableReactiveProperty<string> PlacementJunctionTemplateKey { get; }
    public BindableReactiveProperty<PortReferenceModel?> PendingConnectSourcePort { get; }
    public BindableReactiveProperty<double> GridSnapMeters { get; }
    public BindableReactiveProperty<double> AngleSnapDegrees { get; }
    public BindableReactiveProperty<ViewportOverlayFlags> OverlayFlags { get; }
    public BindableReactiveProperty<string> CameraStatusText { get; }
    public BindableReactiveProperty<bool> HasSplineCursorProbe { get; }
    public BindableReactiveProperty<string> SplineCursorStatusText { get; }
    public BindableReactiveProperty<bool> IsStandaloneMode { get; }

    internal WorldProject? SavedCameraProject { get; private set; }
    internal TransportX.Cameras.CameraPose? SavedCameraPose { get; private set; }

    public Func<string, WorldPoseDegreesModel?>? ResolveSplineFocusPose { get; set; }
    public Func<string, WorldPoseDegreesModel?>? ResolveJunctionFocusPose { get; set; }
    public Func<CameraBookmarkModel?>? CaptureCurrentCameraPose { get; set; }

    public event Action<WorldPoseDegreesModel>? FocusCameraRequested;
    public event Action<int, int>? ChunkJumpRequested;
    public event Action<WorldProject>? StartVerificationRequested;
    public event Action? CancelVerificationStartRequested;
    public event Action? StopVerificationRequested;
    public event Action<CameraBookmarkModel>? ApplyCameraBookmarkRequested;
    public event Action? ActivateViewportRequested;
    public event Action<EditorGlobalShortcut>? GlobalShortcutRequested;

    public void RequestGlobalShortcut(EditorGlobalShortcut shortcut)
    {
        GlobalShortcutRequested?.Invoke(shortcut);
    }

    public WorldWorkspaceService()
    {
        CurrentProject = new BindableReactiveProperty<WorldProject?>(null).AddTo(Disposables);
        ProjectRevision = new BindableReactiveProperty<int>(0).AddTo(Disposables);
        ParseDiagnostics = new BindableReactiveProperty<IReadOnlyList<ParseDiagnostic>>(Array.Empty<ParseDiagnostic>()).AddTo(Disposables);
        ValidationIssues = new BindableReactiveProperty<IReadOnlyList<ValidationIssue>>(Array.Empty<ValidationIssue>()).AddTo(Disposables);
        RuntimeErrors = new BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>>(Array.Empty<TransportX.Diagnostics.Error>()).AddTo(Disposables);
        VerificationErrors = new BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>>(Array.Empty<TransportX.Diagnostics.Error>()).AddTo(Disposables);
        BackgroundScriptDiagnostics = new BindableReactiveProperty<IReadOnlyList<TransportX.Diagnostics.Error>>(Array.Empty<TransportX.Diagnostics.Error>()).AddTo(Disposables);
        IsBackgroundCompiling = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        IsVerificationStarting = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ActiveRenderMode = new BindableReactiveProperty<EditorRenderMode>(EditorRenderMode.EditLivePreview).AddTo(Disposables);
        VerificationSummaryText = new BindableReactiveProperty<string>("編集モード").AddTo(Disposables);
        LastStatusMessage = new BindableReactiveProperty<string>("準備完了").AddTo(Disposables);

        SelectedPropId = new BindableReactiveProperty<string?>(null).AddTo(Disposables);
        SelectedSplineId = new BindableReactiveProperty<string?>(null).AddTo(Disposables);
        SelectedJunctionId = new BindableReactiveProperty<string?>(null).AddTo(Disposables);
        SelectedBackgroundModelIndex = new BindableReactiveProperty<int>(-1).AddTo(Disposables);
        ActiveToolMode = new BindableReactiveProperty<EditorToolMode>(EditorToolMode.Select).AddTo(Disposables);
        PlacementModelKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PlacementSplineTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PlacementJunctionTemplateKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        PendingConnectSourcePort = new BindableReactiveProperty<PortReferenceModel?>(null).AddTo(Disposables);
        GridSnapMeters = new BindableReactiveProperty<double>(0.5).AddTo(Disposables);
        AngleSnapDegrees = new BindableReactiveProperty<double>(15.0).AddTo(Disposables);
        OverlayFlags = new BindableReactiveProperty<ViewportOverlayFlags>(ViewportOverlayFlags.Default).AddTo(Disposables);
        CameraStatusText = new BindableReactiveProperty<string>("Camera Chunk(0,0) (125.0, 10.0, 125.0)").AddTo(Disposables);
        HasSplineCursorProbe = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        SplineCursorStatusText = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        IsStandaloneMode = new BindableReactiveProperty<bool>(false).AddTo(Disposables);

        CurrentProject.Subscribe(proj => IsStandaloneMode.Value = proj is not null && proj.IsStandalone).AddTo(Disposables);

        OverlayFlags.Skip(1).Subscribe(flags =>
        {
            if (SuppressSidecarSync || SuppressDirtyTracking)
            {
                return;
            }

            WorldProject? project = CurrentProject.Value;
            if (project is null || project.IsStandalone)
            {
                return;
            }

            VisibilityLayerSettings updated = new(
                flags.HasFlag(ViewportOverlayFlags.Normal),
                flags.HasFlag(ViewportOverlayFlags.Network),
                flags.HasFlag(ViewportOverlayFlags.Colliders),
                flags.HasFlag(ViewportOverlayFlags.ChunkGrid),
                flags.HasFlag(ViewportOverlayFlags.Anchors),
                flags.HasFlag(ViewportOverlayFlags.Gizmos),
                flags.HasFlag(ViewportOverlayFlags.Traffic));
            if (project.Sidecar.VisibilityLayers != updated)
            {
                project.Sidecar.VisibilityLayers = updated;
                project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
                ProjectRevision.Value++;
            }
        }).AddTo(Disposables);

        SelectedPropId.Subscribe(id =>
        {
            if (id is not null && !SuppressSelectionSync)
            {
                SuppressSelectionSync = true;
                try
                {
                    SelectedSplineId.Value = null;
                    SelectedJunctionId.Value = null;
                    SelectedBackgroundModelIndex.Value = -1;
                    PendingConnectSourcePort.Value = null;
                }
                finally
                {
                    SuppressSelectionSync = false;
                }
            }
        }).AddTo(Disposables);

        SelectedSplineId.Subscribe(id =>
        {
            if (id is not null && !SuppressSelectionSync)
            {
                SuppressSelectionSync = true;
                try
                {
                    SelectedPropId.Value = null;
                    SelectedJunctionId.Value = null;
                    SelectedBackgroundModelIndex.Value = -1;
                }
                finally
                {
                    SuppressSelectionSync = false;
                }
            }
        }).AddTo(Disposables);

        SelectedJunctionId.Subscribe(id =>
        {
            if (id is not null && !SuppressSelectionSync)
            {
                SuppressSelectionSync = true;
                try
                {
                    SelectedPropId.Value = null;
                    SelectedSplineId.Value = null;
                    SelectedBackgroundModelIndex.Value = -1;
                }
                finally
                {
                    SuppressSelectionSync = false;
                }
            }
        }).AddTo(Disposables);

        SelectedBackgroundModelIndex.Subscribe(idx =>
        {
            if (0 <= idx && !SuppressSelectionSync)
            {
                SuppressSelectionSync = true;
                try
                {
                    SelectedPropId.Value = null;
                    SelectedSplineId.Value = null;
                    SelectedJunctionId.Value = null;
                    PendingConnectSourcePort.Value = null;
                }
                finally
                {
                    SuppressSelectionSync = false;
                }
            }
        }).AddTo(Disposables);

        ActiveToolMode.Subscribe(mode =>
        {
            if (mode != EditorToolMode.ConnectPort && PendingConnectSourcePort.Value is not null)
            {
                PendingConnectSourcePort.Value = null;
            }
        }).AddTo(Disposables);

        CommandHistory.HistoryChanged += OnCommandHistoryChanged;
        FileWatcher.FileExternallyChanged += OnExternalFileChanged;
    }

    public WorldProjectLoadResult OpenWorld(string worldInfoPath)
    {
        ArgumentNullException.ThrowIfNull(worldInfoPath);

        WorldProjectLoadResult result = WorldProjectStorage.Load(worldInfoPath);

        SuppressDirtyTracking = true;
        try
        {
            if (ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
            {
                StopVerificationRequested?.Invoke();
            }

            ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
            VerificationErrors.Value = Array.Empty<TransportX.Diagnostics.Error>();
            VerificationSummaryText.Value = "編集モード";
            CommandHistory.Clear();
            SelectedPropId.Value = null;
            SelectedSplineId.Value = null;
            SelectedJunctionId.Value = null;
            SelectedBackgroundModelIndex.Value = -1;
            PendingConnectSourcePort.Value = null;
            SavedCameraProject = null;
            SavedCameraPose = null;
            CurrentProject.Value = result.Project;
            PlacementSplineTemplateKey.Value = GetDefaultSplineTemplateKey(result.Project);
            PlacementJunctionTemplateKey.Value = GetDefaultJunctionTemplateKey(result.Project);
            ParseDiagnostics.Value = result.Diagnostics;
            BackgroundScriptDiagnostics.Value = Array.Empty<TransportX.Diagnostics.Error>();
            ApplySidecarToState(result.Project);
        }
        finally
        {
            SuppressDirtyTracking = false;
        }

        RefreshValidation();
        StartWatchingProject(result.Project);
        ScheduleBackgroundScriptCompile();
        ProjectRevision.Value++;

        int errCount = CountErrors(result.Diagnostics, ValidationIssues.Value);
        LastStatusMessage.Value = 0 < result.Project.ProtectedFiles.Count
            ? $"'{result.Project.WorldInfo.Title}' を開きました (上書き保護ファイル: {result.Project.ProtectedFiles.Count} 件, エラー: {errCount} 件)。"
            : $"'{result.Project.WorldInfo.Title}' を開きました (エラー: {errCount} 件)。";

        return result;
    }

    public WorldProject CreateNewWorld(
        string parentDirectory,
        string author,
        string worldName,
        string title,
        string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        ArgumentException.ThrowIfNullOrWhiteSpace(worldName);

        string worldDir = Path.Combine(parentDirectory, author, worldName);
        string worldInfoPath = Path.Combine(parentDirectory, $"{author}.{worldName}.xml");

        WorldProject project = new WorldProject
        {
            WorldInfoFilePath = worldInfoPath,
            WorldDirectory = worldDir,
        };

        project.WorldInfo.Title = string.IsNullOrWhiteSpace(title) ? worldName : title;
        project.WorldInfo.Description = string.IsNullOrWhiteSpace(description) ? string.Empty : description;
        project.WorldInfo.Author = author;
        project.WorldInfo.Path = "$(bin)TransportX.Scripting.dll";
        project.WorldInfo.Args.Add(Path.Combine(author, worldName, "World.csx"));

        project.Manifest.Dependencies.Add("$(plugins)TransportX.Domains.RoadTraffic.dll");

        ModelListDocument modelList = new ModelListDocument { RelativePath = "Models.txt" };
        project.ModelLists["Models.txt"] = modelList;

        SoundListDocument soundList = new SoundListDocument { RelativePath = "Sounds.txt" };
        project.SoundLists["Sounds.txt"] = soundList;

        LaneLayoutDocument layout1 = CreateDefaultSymmetricLayout("Layout1", "LaneLayouts/Layout1.xml");
        project.LaneLayouts[layout1.Key] = layout1;

        CrossSectionListDocument crossSectionList = new() { RelativePath = "CrossSections.txt" };
        crossSectionList.Entries.Add(new CrossSectionListEntry("Road1L", "CrossSections/Road1L.xml"));
        project.CrossSectionLists["CrossSections.txt"] = crossSectionList;

        CrossSectionDocument road1L = CreateDefaultRoadCrossSection("Road1L", "CrossSections/Road1L.xml");
        project.CrossSections[road1L.Key] = road1L;

        EnvironmentProfileDocument env1 = new EnvironmentProfileDocument { RelativePath = "Environment1.xml" };
        project.Environments["Environment1.xml"] = env1;

        project.Init.ModelLists.Add(new AssetListLoadReference(null, "Models.txt"));
        project.Init.SoundLists.Add(new AssetListLoadReference(null, "Sounds.txt"));
        project.Init.CrossSectionLists.Add("CrossSections.txt");
        project.Init.LaneTraffic.Types.Add(new LaneTrafficTypeDefinition("Pedestrians", "歩行者", "#FFFF00"));
        project.Init.LaneTraffic.Types.Add(new LaneTrafficTypeDefinition("Buses", "バス", "#00FF00"));
        project.Init.LaneTraffic.Types.Add(new LaneTrafficTypeDefinition("NormalCars", "その他自動車", "#0000FF"));
        project.Init.LaneTraffic.Groups.Add(new LaneTrafficGroupDefinition("Cars", new List<string> { "Buses", "NormalCars" }, "#00FFFF"));
        project.Init.LaneLayouts.Add(new ResourceLoadReference("Layout1", "LaneLayouts/Layout1.xml"));

        SplineTemplateDocument spline1 = new SplineTemplateDocument
        {
            Key = "Spline1",
            RelativePath = "Templates/Splines/Spline1.csx",
            OutletLayoutKey = "Layout1",
        };
        spline1.Extrusions.Add(new SplineTemplateExtrusionRule
        {
            Key = "RoadSurface",
            CrossSectionKey = "Road1L",
        });
        project.SplineTemplates[spline1.Key] = spline1;

        project.Placement.EnvironmentPath = "Environment1.xml";
        SplinePlacementNode starterSpline = new SplinePlacementNode
        {
            Id = "spline_001",
            Key = "spline_001",
            TemplateKey = "Spline1",
            Origin = SplineOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.Identity),
        };
        starterSpline.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, 50.0, null));
        project.Placement.Splines.Add(starterSpline);

        WorldProjectStorage.Save(project, dirtyOnly: false);

        SuppressDirtyTracking = true;
        try
        {
            if (ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
            {
                StopVerificationRequested?.Invoke();
            }

            ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
            VerificationErrors.Value = Array.Empty<TransportX.Diagnostics.Error>();
            VerificationSummaryText.Value = "編集モード";
            CommandHistory.Clear();
            SelectedPropId.Value = null;
            SelectedSplineId.Value = null;
            SelectedJunctionId.Value = null;
            SelectedBackgroundModelIndex.Value = -1;
            PendingConnectSourcePort.Value = null;
            SavedCameraProject = null;
            SavedCameraPose = null;
            CurrentProject.Value = project;
            PlacementSplineTemplateKey.Value = GetDefaultSplineTemplateKey(project);
            PlacementJunctionTemplateKey.Value = GetDefaultJunctionTemplateKey(project);
            ParseDiagnostics.Value = Array.Empty<ParseDiagnostic>();
            BackgroundScriptDiagnostics.Value = Array.Empty<TransportX.Diagnostics.Error>();
            ApplySidecarToState(project);
        }
        finally
        {
            SuppressDirtyTracking = false;
        }

        RefreshValidation();
        StartWatchingProject(project);
        ScheduleBackgroundScriptCompile();
        ProjectRevision.Value++;
        LastStatusMessage.Value = $"新規ワールド '{project.WorldInfo.Title}' を作成しました。";
        return project;
    }

    internal void SaveCameraPose(WorldProject project, TransportX.Cameras.CameraPose pose)
    {
        ArgumentNullException.ThrowIfNull(project);
        SavedCameraProject = project;
        SavedCameraPose = pose;
    }

    public WorldProjectSaveResult Save(bool dirtyOnly)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return new WorldProjectSaveResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<ParseDiagnostic>());
        }

        if (project.IsStandalone)
        {
            WorldProjectSaveResult standaloneResult = WorldProjectStorage.SaveStandaloneTemplates(project, dirtyOnly);
            ProjectRevision.Value++;
            LastStatusMessage.Value = 0 < standaloneResult.SkippedProtectedFiles.Count
                ? $"{standaloneResult.WrittenFiles.Count} 件を保存 / {standaloneResult.SkippedProtectedFiles.Count} 件は上書き保護のためスキップしました。"
                : $"{standaloneResult.WrittenFiles.Count} 件のテンプレートファイルを保存しました。";
            return standaloneResult;
        }

        CameraBookmarkModel? latestCam = CaptureCurrentCameraPose?.Invoke();
        if (latestCam is null && SavedCameraProject == project && SavedCameraPose is TransportX.Cameras.CameraPose storedCam)
        {
            latestCam = new CameraBookmarkModel(
                "Last",
                storedCam.Chunk.X,
                storedCam.Chunk.Z,
                storedCam.Position.X,
                storedCam.Position.Y,
                storedCam.Position.Z,
                double.RadiansToDegrees(storedCam.Angle.X),
                double.RadiansToDegrees(storedCam.Angle.Y),
                0.0);
        }

        if (latestCam is not null && !Equals(project.Sidecar.LastCameraPose, latestCam))
        {
            project.Sidecar.LastCameraPose = latestCam;
            project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
        }

        List<string> candidatePaths = CollectSaveCandidatePaths(project, dirtyOnly);
        FileWatcher.SuppressPaths(candidatePaths, FileWatcherSaveSuppressionDuration);
        WorldProjectSaveResult result = WorldProjectStorage.Save(project, dirtyOnly);
        FileWatcher.SuppressPaths(result.WrittenFiles, FileWatcherSaveSuppressionDuration);
        ScheduleBackgroundScriptCompile();
        ProjectRevision.Value++;

        LastStatusMessage.Value = 0 < result.SkippedProtectedFiles.Count
            ? $"{result.WrittenFiles.Count} 件を保存 / {result.SkippedProtectedFiles.Count} 件は上書き保護のためスキップしました。"
            : $"{result.WrittenFiles.Count} 件のファイルを保存しました。";

        return result;
    }

    private void ApplySidecarToState(WorldProject project)
    {
        SuppressSidecarSync = true;
        try
        {
            VisibilityLayerSettings vl = project.Sidecar.VisibilityLayers;
            ViewportOverlayFlags flags = ViewportOverlayFlags.None;
            if (vl.Normal)
            {
                flags |= ViewportOverlayFlags.Normal;
            }

            if (vl.Network)
            {
                flags |= ViewportOverlayFlags.Network;
            }

            if (vl.Colliders)
            {
                flags |= ViewportOverlayFlags.Colliders;
            }

            if (vl.ChunkGrid)
            {
                flags |= ViewportOverlayFlags.ChunkGrid;
            }

            if (vl.Anchors)
            {
                flags |= ViewportOverlayFlags.Anchors;
            }

            if (vl.Gizmos)
            {
                flags |= ViewportOverlayFlags.Gizmos;
            }

            if (vl.Traffic)
            {
                flags |= ViewportOverlayFlags.Traffic;
            }

            OverlayFlags.Value = flags;
        }
        finally
        {
            SuppressSidecarSync = false;
        }

        if (project.Sidecar.LastCameraPose is CameraBookmarkModel lastCam)
        {
            float pitchRad = float.DegreesToRadians((float)lastCam.RotationX);
            float yawRad = float.DegreesToRadians((float)lastCam.RotationY);
            SavedCameraProject = project;
            SavedCameraPose = new TransportX.Cameras.CameraPose(
                new TransportX.Spatial.ChunkIndex(lastCam.ChunkX, lastCam.ChunkZ),
                new System.Numerics.Vector3((float)lastCam.X, (float)lastCam.Y, (float)lastCam.Z),
                new System.Numerics.Vector2(pitchRad, yawRad));
        }
    }

    public void Execute(IEditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        CommandHistory.Execute(command);
    }

    public bool Undo()
    {
        return CommandHistory.Undo();
    }

    public bool Redo()
    {
        return CommandHistory.Redo();
    }

    public bool AddCameraBookmark(string name, CameraBookmarkModel? explicitPose = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        CameraBookmarkModel? pose = explicitPose ?? CaptureCurrentCameraPose?.Invoke();
        if (pose is null && SavedCameraProject == project && SavedCameraPose is TransportX.Cameras.CameraPose stored)
        {
            pose = new CameraBookmarkModel(
                name,
                stored.Chunk.X,
                stored.Chunk.Z,
                stored.Position.X,
                stored.Position.Y,
                stored.Position.Z,
                double.RadiansToDegrees(stored.Angle.X),
                double.RadiansToDegrees(stored.Angle.Y),
                0.0);
        }

        if (pose is null)
        {
            pose = new CameraBookmarkModel(name, 0, 0, 125.0, 10.0, 125.0, 15.0, 0.0, 0.0);
        }

        string trimmedName = string.IsNullOrWhiteSpace(name)
            ? $"視点 {project.Sidecar.CameraBookmarks.Count + 1}"
            : name.Trim();
        CameraBookmarkModel entry = pose with { Name = trimmedName };
        project.Sidecar.CameraBookmarks.Add(entry);
        project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
        ProjectRevision.Value++;
        LastStatusMessage.Value = $"カメラブックマーク '{trimmedName}' を追加しました。";
        return true;
    }

    public bool RemoveCameraBookmark(int index)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || index < 0 || project.Sidecar.CameraBookmarks.Count <= index)
        {
            return false;
        }

        string removedName = project.Sidecar.CameraBookmarks[index].Name;
        project.Sidecar.CameraBookmarks.RemoveAt(index);
        project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
        ProjectRevision.Value++;
        LastStatusMessage.Value = $"カメラブックマーク '{removedName}' を削除しました。";
        return true;
    }

    public bool JumpToCameraBookmark(int index)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || index < 0 || project.Sidecar.CameraBookmarks.Count <= index)
        {
            return false;
        }

        CameraBookmarkModel bookmark = project.Sidecar.CameraBookmarks[index];
        ApplyCameraBookmarkRequested?.Invoke(bookmark);
        LastStatusMessage.Value = $"カメラをブックマーク '{bookmark.Name}' へ移動しました。";
        return true;
    }

    public bool SetPlayerExecutablePath(string? path)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string? normalized = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        if (string.Equals(project.Sidecar.PlayerExecutablePath, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        project.Sidecar.PlayerExecutablePath = normalized;
        project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
        ProjectRevision.Value++;
        return true;
    }

    public bool SetWorldUserCode(string? newUserCode)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、<user-code> を編集できません。";
            return false;
        }

        string? targetValue = string.IsNullOrEmpty(newUserCode) ? null : newUserCode;
        string? oldValue = project.Placement.UserCode;
        if (string.Equals(oldValue, targetValue, StringComparison.Ordinal))
        {
            return false;
        }

        WorldFileTarget fileTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new MergeableValueCommand<string?>(
            "World.csx の <user-code> を編集",
            "World.UserCode",
            InvalidationScope.None,
            fileTarget,
            oldValue,
            targetValue,
            val => project.Placement.UserCode = val));
        return true;
    }

    public bool ClearProtectedFlagAndMarkDirty(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        string normalized = WorldProject.NormalizeRelativePath(relativePath);
        int removedCount = project.ProtectedFiles.RemoveWhere(
            p => string.Equals(WorldProject.NormalizeRelativePath(p), normalized, StringComparison.OrdinalIgnoreCase));
        if (removedCount == 0)
        {
            return false;
        }

        WorldFileKind kind = ResolveFileKind(project, normalized);
        project.MarkDirty(kind, normalized);

        List<ParseDiagnostic> remainingDiag = new();
        foreach (ParseDiagnostic pd in ParseDiagnostics.Value)
        {
            string pdRel = WorldProject.NormalizeRelativePath(pd.FilePath);
            if (!string.Equals(pdRel, normalized, StringComparison.OrdinalIgnoreCase)
                && !pd.FilePath.EndsWith(normalized.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                remainingDiag.Add(pd);
            }
        }

        ParseDiagnostics.Value = remainingDiag;
        RefreshValidation();
        ProjectRevision.Value++;
        LastStatusMessage.Value = $"'{normalized}' の上書き保護を解除し、再生成を許可しました (保存で上書きされます)。";
        return true;
    }

    private static WorldFileKind ResolveFileKind(WorldProject project, string normalizedRel)
    {
        if (string.Equals(WorldProject.NormalizeRelativePath(project.Placement.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
        {
            return WorldFileKind.WorldCsx;
        }

        if (string.Equals(WorldProject.NormalizeRelativePath(project.Init.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
        {
            return WorldFileKind.InitCsx;
        }

        if (project.SplineTemplates.Values.Any(t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.SplineTemplateCsx;
        }

        if (project.JunctionTemplates.Values.Any(t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.JunctionTemplateCsx;
        }

        if (project.CrossSections.Values.Any(c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.CrossSectionXml;
        }

        if (project.LaneLayouts.Values.Any(l => string.Equals(WorldProject.NormalizeRelativePath(l.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.LaneLayoutXml;
        }

        if (project.Environments.Values.Any(e => string.Equals(WorldProject.NormalizeRelativePath(e.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.EnvironmentXml;
        }

        if (project.ModelLists.Values.Any(m => string.Equals(WorldProject.NormalizeRelativePath(m.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.ModelsTxt;
        }

        if (project.SoundLists.Values.Any(s => string.Equals(WorldProject.NormalizeRelativePath(s.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.SoundsTxt;
        }

        if (project.CrossSectionLists.Values.Any(c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)))
        {
            return WorldFileKind.CrossSectionsTxt;
        }

        return WorldFileKind.WorldCsx;
    }

    private static List<string> CollectSaveCandidatePaths(WorldProject project, bool dirtyOnly)
    {
        List<string> paths = new();
        if (!string.IsNullOrWhiteSpace(project.WorldInfoFilePath))
        {
            paths.Add(Path.GetFullPath(project.WorldInfoFilePath));
        }

        if (!string.IsNullOrWhiteSpace(project.WorldDirectory))
        {
            string worldDir = project.WorldDirectory;
            paths.Add(Path.GetFullPath(Path.Combine(worldDir, "__Editor.csx")));
            paths.Add(Path.GetFullPath(Path.Combine(worldDir, "__Editor.json")));

            foreach (WorldFileTarget dirty in project.DirtyFiles)
            {
                if (!string.IsNullOrWhiteSpace(dirty.RelativePath))
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(dirty.RelativePath))));
                }
            }

            if (!dirtyOnly)
            {
                paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(project.Placement.RelativePath))));
                paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProjectStorage.TemplatesLoadRelativePath)));
                paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(Path.ChangeExtension(project.Placement.RelativePath, ".manifest.xml")))));
                paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(project.Init.RelativePath))));
                foreach (ModelListDocument m in project.ModelLists.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(m.RelativePath))));
                }

                foreach (SoundListDocument s in project.SoundLists.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(s.RelativePath))));
                }

                foreach (CrossSectionListDocument csList in project.CrossSectionLists.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(csList.RelativePath))));
                }

                foreach (LaneLayoutDocument l in project.LaneLayouts.Values)
                {
                    if (l.IsOppositionDerived || string.IsNullOrEmpty(l.RelativePath))
                    {
                        continue;
                    }

                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(l.RelativePath))));
                }

                foreach (CrossSectionDocument c in project.CrossSections.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(c.RelativePath))));
                }

                foreach (EnvironmentProfileDocument e in project.Environments.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProject.NormalizeRelativePath(e.RelativePath))));
                }

                foreach (SplineTemplateDocument st in project.SplineTemplates.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProjectStorage.GetSplineTemplateRelativePath(st))));
                }

                foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values)
                {
                    paths.Add(Path.GetFullPath(Path.Combine(worldDir, WorldProjectStorage.GetJunctionTemplateRelativePath(jt))));
                }
            }
        }

        return paths;
    }

    public void RefreshValidation()
    {
        WorldProject? project = CurrentProject.Value;
        ValidationIssues.Value = project is null
            ? Array.Empty<ValidationIssue>()
            : WorldValidator.Validate(project);
    }

    private void OnCommandHistoryChanged(object? sender, CommandExecutedEventArgs e)
    {
        if (SuppressDirtyTracking)
        {
            return;
        }

        WorldProject? project = CurrentProject.Value;
        if (project is not null && e.Command is not null)
        {
            foreach (WorldFileTarget target in e.Command.AffectedFiles)
            {
                project.MarkDirty(target.Kind, target.RelativePath);
            }
        }

        RefreshValidation();
        ScheduleBackgroundScriptCompile();
        ProjectRevision.Value++;
    }

    private static int CountErrors(
        IReadOnlyList<ParseDiagnostic> parseDiagnostics,
        IReadOnlyList<ValidationIssue> validationIssues)
    {
        int count = 0;
        foreach (ParseDiagnostic pd in parseDiagnostics)
        {
            if (pd.Severity == DiagnosticSeverity.Error)
            {
                count++;
            }
        }

        foreach (ValidationIssue vi in validationIssues)
        {
            if (vi.Severity == ValidationSeverity.Error)
            {
                count++;
            }
        }

        return count;
    }

    private static LaneLayoutDocument CreateDefaultSymmetricLayout(string key, string relativePath)
    {
        LaneLayoutDocument doc = new LaneLayoutDocument
        {
            Key = key,
            RelativePath = relativePath,
        };
        doc.Lanes.Add(new LaneDefinition("Pedestrians", LaneFlowDirections.InOut, -6.25f, 0.0f, 1.5f, 1.25f));
        doc.Lanes.Add(new LaneDefinition("Cars", LaneFlowDirections.Out, -2.0f, -0.12f, 2.75f, 2.0f));
        doc.Lanes.Add(new LaneDefinition("Cars", LaneFlowDirections.In, 2.0f, -0.12f, 2.0f, 2.75f));
        doc.Lanes.Add(new LaneDefinition("Pedestrians", LaneFlowDirections.InOut, 6.25f, 0.0f, 1.25f, 1.5f));
        return doc;
    }

    private static CrossSectionDocument CreateDefaultRoadCrossSection(string key, string relativePath)
    {
        CrossSectionDocument doc = new CrossSectionDocument
        {
            Key = key,
            RelativePath = relativePath,
        };
        doc.Vertices.Add(new CrossSectionVertexModel { Key = "LeftEdge", X = -4.25f, Y = -0.12f, NormalX = 0f, NormalY = 1f, U = -3.54f });
        doc.Vertices.Add(new CrossSectionVertexModel { Key = "RightEdge", X = 4.25f, Y = -0.12f, NormalX = 0f, NormalY = 1f, U = 3.54f });
        doc.Materials.Add(new CrossSectionMaterialModel { Name = "Asphalt", Roughness = 0.7f });
        doc.ColliderMaterials.Add(new CrossSectionColliderMaterialModel { Name = "Default", FrictionCoefficient = 0.9f, MaxRecoveryVelocity = 5.0f });

        CrossSectionSurfaceModel surface = new CrossSectionSurfaceModel
        {
            VInterval = 1.0f,
            VOffset = 0.0f,
            MaterialName = "Asphalt",
            ColliderMaterialName = "Default",
        };
        surface.VertexKeys.Add("LeftEdge");
        surface.VertexKeys.Add("RightEdge");
        doc.Surfaces.Add(surface);
        return doc;
    }

    public void Dispose()
    {
        SharedPreviewRenderer?.Dispose();
        SharedPreviewRenderer = null;
        SharedPreviewLastProject = null;
        TemplatePreviewOrbitStates.Clear();

        FileWatcher.FileExternallyChanged -= OnExternalFileChanged;
        FileWatcher.Dispose();

        CancellationTokenSource? cts;
        lock (BackgroundCompileLock)
        {
            cts = BackgroundCompileCts;
            BackgroundCompileCts = null;
        }

        cts?.Cancel();
        cts?.Dispose();

        CommandHistory.HistoryChanged -= OnCommandHistoryChanged;
        Disposables.Dispose();
    }
}
