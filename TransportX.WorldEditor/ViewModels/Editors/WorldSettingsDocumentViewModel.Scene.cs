using System;
using System.IO;
using System.Threading.Tasks;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;

namespace TransportX.WorldEditor.ViewModels.Editors;

public sealed partial class WorldSettingsDocumentViewModel
{
    public BindableReactiveProperty<bool> IsWorldEditable { get; private set; } = null!;

    // Camera initial pose (World.csx)
    public BindableReactiveProperty<decimal?> CameraChunkX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraChunkZ { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraPosX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraPosY { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraPosZ { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraRotX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraRotY { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> CameraRotZ { get; private set; } = null!;

    // DirectionalLight (World.csx)
    public BindableReactiveProperty<string> LightColorHex { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> LightDirectionX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> LightDirectionY { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> LightDirectionZ { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> LightIntensity { get; private set; } = null!;

    // Avatar (World.csx)
    public BindableReactiveProperty<string> AvatarXmlPath { get; private set; } = null!;
    public BindableReactiveProperty<bool> AvatarHasInitialPose { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarChunkX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarChunkZ { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarPosX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarPosY { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarPosZ { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarRotX { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarRotY { get; private set; } = null!;
    public BindableReactiveProperty<decimal?> AvatarRotZ { get; private set; } = null!;

    public ReactiveCommand<Unit> BrowseAvatarXmlCommand { get; private set; } = null!;
    public ReactiveCommand<Unit> ClearAvatarCommand { get; private set; } = null!;

    private void InitializeSceneSettings()
    {
        IsWorldEditable = new BindableReactiveProperty<bool>(true).AddTo(Disposables);

        CameraChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CameraChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CameraPosX = new BindableReactiveProperty<decimal?>(125m).AddTo(Disposables);
        CameraPosY = new BindableReactiveProperty<decimal?>(10m).AddTo(Disposables);
        CameraPosZ = new BindableReactiveProperty<decimal?>(125m).AddTo(Disposables);
        CameraRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CameraRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        CameraRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        LightColorHex = new BindableReactiveProperty<string>("#FFFFFF").AddTo(Disposables);
        LightDirectionX = new BindableReactiveProperty<decimal?>(-1m).AddTo(Disposables);
        LightDirectionY = new BindableReactiveProperty<decimal?>(-4m).AddTo(Disposables);
        LightDirectionZ = new BindableReactiveProperty<decimal?>(2m).AddTo(Disposables);
        LightIntensity = new BindableReactiveProperty<decimal?>(100000m).AddTo(Disposables);

        AvatarXmlPath = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        AvatarHasInitialPose = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        AvatarChunkX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarChunkZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarPosX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarPosY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarPosZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        AvatarRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        BrowseAvatarXmlCommand = new ReactiveCommand<Unit>(u => { _ = BrowseAvatarXmlAsync(); }).AddTo(Disposables);
        ClearAvatarCommand = new ReactiveCommand<Unit>(_ => ClearAvatar()).AddTo(Disposables);

        HookSceneCommit(CameraChunkX, CommitCameraPose);
        HookSceneCommit(CameraChunkZ, CommitCameraPose);
        HookSceneCommit(CameraPosX, CommitCameraPose);
        HookSceneCommit(CameraPosY, CommitCameraPose);
        HookSceneCommit(CameraPosZ, CommitCameraPose);
        HookSceneCommit(CameraRotX, CommitCameraPose);
        HookSceneCommit(CameraRotY, CommitCameraPose);
        HookSceneCommit(CameraRotZ, CommitCameraPose);

        HookSceneCommit(LightColorHex, CommitDirectionalLight);
        HookSceneCommit(LightDirectionX, CommitDirectionalLight);
        HookSceneCommit(LightDirectionY, CommitDirectionalLight);
        HookSceneCommit(LightDirectionZ, CommitDirectionalLight);
        HookSceneCommit(LightIntensity, CommitDirectionalLight);

        HookSceneCommit(AvatarXmlPath, () => CommitAvatarSettings());
        HookSceneCommit(AvatarHasInitialPose, () => CommitAvatarSettings());
        HookSceneCommit(AvatarChunkX, () => CommitAvatarSettings());
        HookSceneCommit(AvatarChunkZ, () => CommitAvatarSettings());
        HookSceneCommit(AvatarPosX, () => CommitAvatarSettings());
        HookSceneCommit(AvatarPosY, () => CommitAvatarSettings());
        HookSceneCommit(AvatarPosZ, () => CommitAvatarSettings());
        HookSceneCommit(AvatarRotX, () => CommitAvatarSettings());
        HookSceneCommit(AvatarRotY, () => CommitAvatarSettings());
        HookSceneCommit(AvatarRotZ, () => CommitAvatarSettings());
    }

    private void HookSceneCommit<T>(BindableReactiveProperty<T> prop, Action commitAction)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (IsSyncing || IsWorldProtected.Value)
            {
                return;
            }

            commitAction();
        }).AddTo(Disposables);
    }

    private void SyncSceneSettingsFromModel(WorldProject? project)
    {
        if (project is null)
        {
            IsWorldEditable.Value = false;
            CameraChunkX.Value = 0m;
            CameraChunkZ.Value = 0m;
            CameraPosX.Value = 125m;
            CameraPosY.Value = 10m;
            CameraPosZ.Value = 125m;
            CameraRotX.Value = 0m;
            CameraRotY.Value = 0m;
            CameraRotZ.Value = 0m;

            LightColorHex.Value = "#FFFFFF";
            LightDirectionX.Value = -1m;
            LightDirectionY.Value = -4m;
            LightDirectionZ.Value = 2m;
            LightIntensity.Value = 100000m;

            AvatarXmlPath.Value = string.Empty;
            AvatarHasInitialPose.Value = false;
            AvatarChunkX.Value = 0m;
            AvatarChunkZ.Value = 0m;
            AvatarPosX.Value = 0m;
            AvatarPosY.Value = 0m;
            AvatarPosZ.Value = 0m;
            AvatarRotX.Value = 0m;
            AvatarRotY.Value = 0m;
            AvatarRotZ.Value = 0m;
            return;
        }

        IsWorldEditable.Value = !IsWorldProtected.Value;
        if (IsCommitting)
        {
            return;
        }

        WorldPoseDegreesModel cam = project.Placement.Camera.Pose;
        CameraChunkX.Value = cam.Chunk.X;
        CameraChunkZ.Value = cam.Chunk.Z;
        CameraPosX.Value = (decimal)cam.LocalPose.X;
        CameraPosY.Value = (decimal)cam.LocalPose.Y;
        CameraPosZ.Value = (decimal)cam.LocalPose.Z;
        CameraRotX.Value = (decimal)cam.LocalPose.RotationX;
        CameraRotY.Value = (decimal)cam.LocalPose.RotationY;
        CameraRotZ.Value = (decimal)cam.LocalPose.RotationZ;

        DirectionalLightModel light = project.Placement.DirectionalLight;
        LightColorHex.Value = light.ColorHex;
        LightDirectionX.Value = (decimal)light.DirectionX;
        LightDirectionY.Value = (decimal)light.DirectionY;
        LightDirectionZ.Value = (decimal)light.DirectionZ;
        LightIntensity.Value = (decimal)light.Intensity;

        AvatarSettingsModel? avatar = project.Placement.Avatar;
        AvatarXmlPath.Value = avatar?.XmlPath ?? string.Empty;
        AvatarHasInitialPose.Value = avatar?.InitialPose.HasValue ?? false;
        WorldPoseDegreesModel avatarPose = avatar?.InitialPose ?? new WorldPoseDegreesModel(ChunkIndexModel.Zero, PoseDegreesModel.Identity);
        AvatarChunkX.Value = avatarPose.Chunk.X;
        AvatarChunkZ.Value = avatarPose.Chunk.Z;
        AvatarPosX.Value = (decimal)avatarPose.LocalPose.X;
        AvatarPosY.Value = (decimal)avatarPose.LocalPose.Y;
        AvatarPosZ.Value = (decimal)avatarPose.LocalPose.Z;
        AvatarRotX.Value = (decimal)avatarPose.LocalPose.RotationX;
        AvatarRotY.Value = (decimal)avatarPose.LocalPose.RotationY;
        AvatarRotZ.Value = (decimal)avatarPose.LocalPose.RotationZ;
    }

    private void CommitCameraPose()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        WorldPoseDegreesModel oldPose = project.Placement.Camera.Pose;
        WorldPoseDegreesModel newPose = new(
            new ChunkIndexModel((int)(CameraChunkX.Value ?? 0m), (int)(CameraChunkZ.Value ?? 0m)),
            new PoseDegreesModel(
                (double)(CameraPosX.Value ?? 0m),
                (double)(CameraPosY.Value ?? 0m),
                (double)(CameraPosZ.Value ?? 0m),
                (double)(CameraRotX.Value ?? 0m),
                (double)(CameraRotY.Value ?? 0m),
                (double)(CameraRotZ.Value ?? 0m)));
        if (oldPose == newPose)
        {
            return;
        }

        WorldFileTarget target = new(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new MergeableValueCommand<WorldPoseDegreesModel>(
                "カメラ初期位置を変更",
                "World.Camera.Pose",
                InvalidationScope.FullRebuild,
                target,
                oldPose,
                newPose,
                v => project.Placement.Camera.Pose = v));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void CommitDirectionalLight()
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        DirectionalLightModel current = project.Placement.DirectionalLight;
        DirectionalLightSnapshot oldSnap = new(
            current.ColorHex,
            current.DirectionX,
            current.DirectionY,
            current.DirectionZ,
            current.Intensity);
        DirectionalLightSnapshot newSnap = new(
            string.IsNullOrWhiteSpace(LightColorHex.Value) ? "#FFFFFF" : LightColorHex.Value.Trim(),
            (double)(LightDirectionX.Value ?? -1m),
            (double)(LightDirectionY.Value ?? -4m),
            (double)(LightDirectionZ.Value ?? 2m),
            double.Max(0.0, (double)(LightIntensity.Value ?? 100000m)));
        if (oldSnap == newSnap)
        {
            return;
        }

        WorldFileTarget target = new(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new MergeableValueCommand<DirectionalLightSnapshot>(
                "平行光源を変更",
                "World.DirectionalLight",
                InvalidationScope.FullRebuild,
                target,
                oldSnap,
                newSnap,
                v =>
                {
                    project.Placement.DirectionalLight.ColorHex = v.ColorHex;
                    project.Placement.DirectionalLight.DirectionX = v.DirectionX;
                    project.Placement.DirectionalLight.DirectionY = v.DirectionY;
                    project.Placement.DirectionalLight.DirectionZ = v.DirectionZ;
                    project.Placement.DirectionalLight.Intensity = v.Intensity;
                }));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void CommitAvatarSettings(bool allowMerge = true)
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        AvatarSettingsSnapshot oldSnap = project.Placement.Avatar is null
            ? new AvatarSettingsSnapshot(string.Empty, null)
            : new AvatarSettingsSnapshot(project.Placement.Avatar.XmlPath, project.Placement.Avatar.InitialPose);

        string xmlPath = AvatarXmlPath.Value.Trim();
        WorldPoseDegreesModel? initialPose = AvatarHasInitialPose.Value
            ? new WorldPoseDegreesModel(
                new ChunkIndexModel((int)(AvatarChunkX.Value ?? 0m), (int)(AvatarChunkZ.Value ?? 0m)),
                new PoseDegreesModel(
                    (double)(AvatarPosX.Value ?? 0m),
                    (double)(AvatarPosY.Value ?? 0m),
                    (double)(AvatarPosZ.Value ?? 0m),
                    (double)(AvatarRotX.Value ?? 0m),
                    (double)(AvatarRotY.Value ?? 0m),
                    (double)(AvatarRotZ.Value ?? 0m)))
            : null;

        AvatarSettingsSnapshot newSnap = new(xmlPath, initialPose);
        if (oldSnap == newSnap)
        {
            return;
        }

        static void ApplyAvatarSnapshot(WorldProject targetProject, AvatarSettingsSnapshot snap)
        {
            if (string.IsNullOrEmpty(snap.XmlPath) && !snap.InitialPose.HasValue)
            {
                targetProject.Placement.Avatar = null;
            }
            else
            {
                targetProject.Placement.Avatar = new AvatarSettingsModel
                {
                    XmlPath = snap.XmlPath,
                    InitialPose = snap.InitialPose,
                };
            }
        }

        WorldFileTarget target = new(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        IsCommitting = true;
        try
        {
            if (allowMerge)
            {
                Workspace.Execute(new MergeableValueCommand<AvatarSettingsSnapshot>(
                    "アバター設定を変更",
                    "World.Avatar",
                    InvalidationScope.None,
                    target,
                    oldSnap,
                    newSnap,
                    v => ApplyAvatarSnapshot(project, v)));
            }
            else
            {
                Workspace.Execute(new DelegateEditorCommand(
                    "アバター設定をクリア",
                    InvalidationScope.None,
                    target,
                    () => ApplyAvatarSnapshot(project, newSnap),
                    () => ApplyAvatarSnapshot(project, oldSnap)));
            }
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private async Task BrowseAvatarXmlAsync()
    {
        if (DialogService is null || IsWorldProtected.Value)
        {
            return;
        }

        WorldProject? project = Workspace.CurrentProject.Value;
        string initialDir = project?.WorldDirectory ?? AppContext.BaseDirectory;
        string? picked = await DialogService.PickAssetFileAsync(
            "アバター XML ファイルを選択",
            initialDir,
            "XML ファイル",
            new string[] { "*.xml" });
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        string formatted = picked;
        if (project is not null && !string.IsNullOrWhiteSpace(project.WorldDirectory))
        {
            try
            {
                string rel = Path.GetRelativePath(project.WorldDirectory, picked).Replace('\\', '/');
                if (!Path.IsPathRooted(rel))
                {
                    formatted = rel;
                }
            }
            catch (Exception)
            {
                formatted = picked;
            }
        }

        AvatarXmlPath.Value = formatted;
    }

    private void ClearAvatar()
    {
        if (IsWorldProtected.Value)
        {
            return;
        }

        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            AvatarXmlPath.Value = string.Empty;
            AvatarHasInitialPose.Value = false;
        }
        finally
        {
            IsSyncing = prevSync;
        }

        CommitAvatarSettings(allowMerge: false);
    }

    private readonly record struct DirectionalLightSnapshot(
        string ColorHex,
        double DirectionX,
        double DirectionY,
        double DirectionZ,
        double Intensity);

    private readonly record struct AvatarSettingsSnapshot(
        string XmlPath,
        WorldPoseDegreesModel? InitialPose);
}
