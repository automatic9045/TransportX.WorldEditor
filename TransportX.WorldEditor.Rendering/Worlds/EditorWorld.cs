using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Numerics;
using System.Text;
using TransportX.Cameras;
using TransportX.Collections;
using TransportX.Dependency;
using TransportX.Environment;
using TransportX.Extensions.Network.Elements;
using TransportX.Network;
using TransportX.Rendering;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Rendering.Assets;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Overlays;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.Worlds;
using Vortice.Mathematics;

using TxDiagnostics = TransportX.Diagnostics;
using TxDirectionalLight = TransportX.Worlds.DirectionalLight;
using TxExtensionsColor = TransportX.Extensions.Utilities.ColorExtensions;

namespace TransportX.WorldEditor.Rendering.Worlds;

/// <summary>
/// Runtime instance metadata pairing a placed editor <see cref="ChunkPropPlacement"/>
/// with its live <see cref="TransformedModel"/> and local model bounding box.
/// </summary>
public sealed class PropRenderEntry
{
    public ChunkPropPlacement Placement { get; set; }
    public ChunkIndex ChunkIndex { get; set; }
    public TransformedModel Model { get; set; }
    public BoundingBox LocalBounds { get; }

    public PropRenderEntry(
        ChunkPropPlacement placement,
        ChunkIndex chunkIndex,
        TransformedModel model,
        BoundingBox localBounds)
    {
        Placement = placement;
        ChunkIndex = chunkIndex;
        Model = model;
        LocalBounds = localBounds;
    }
}

/// <summary>
/// Incremental live-preview <see cref="WorldBase"/> executed inside the GUI editor viewport.
/// Reuses TransportX's 7-pass PBR <c>Renderer</c>, chunks, physics static handles,
/// and <c>DebugPass</c> wireframe overlays without full script compilation on every edit.
/// </summary>
public sealed partial class EditorWorld : WorldBase
{
    private readonly ModelCollection ModelsStore = new();
    private readonly Dictionary<string, PropRenderEntry> PropEntries = new(StringComparer.Ordinal);
    private readonly List<OverlayTransformedModel> PersistentOverlayHandles = new();
    private readonly List<(Chunk Chunk, OverlayTransformedModel Handle)> DynamicNetworkOverlays = new();
    private readonly List<(Chunk Chunk, OverlayTransformedModel Handle)> SplineCursorOverlays = new();
    private readonly List<IModel> OwnedDynamicNetworkHighlightModels = new();
    private readonly List<Chunk> GridChunks = new();

    private BuiltSplineNetworkResult? ActiveSplineNetwork;
    private WireframeDebugModel? ChunkGridModel;
    private WireframeDebugModel? FreePortMarkerModel;
    private WireframeDebugModel? ConnectedPortMarkerModel;
    private WireframeDebugModel? SelectedPortMarkerModel;
    private WireframeDebugModel? AnchorFlagModel;
    private WireframeDebugModel? SplineCursorCenterMarkerModel;
    private WireframeDebugModel? SplineCursorLanePointMarkerModel;
    private OverlayTransformedModel? SelectionBoxOverlay;
    private OverlayTransformedModel? TranslateXOverlay;
    private OverlayTransformedModel? TranslateYOverlay;
    private OverlayTransformedModel? TranslateZOverlay;
    private OverlayTransformedModel? RotateYOverlay;
    private OverlayTransformedModel? PlacementCursorOverlay;
    private string LastModelsSignature = string.Empty;
    private string LastNetworkSignature = string.Empty;
    private string LastNetworkOverlayStateKey = string.Empty;
    private ChunkIndex? LastGridCameraChunk;
    private bool LastGridVisible;
    private int LastGridDrawChunkCount;
    private bool CurrentNormalVisible = true;
    private bool? LastNormalVisible;
    private BoundingBox? LastSelectionBounds;
    private bool Disposed;

    /// <summary>
    /// Chunk range matching <c>RendererOptions.DrawChunkCount</c> (grid draws radius = <c>GridDrawChunkCount - 1</c>).
    /// </summary>
    public int GridDrawChunkCount { get; set; } = 3;

    public override IModelCollection Models => ModelsStore;
    public override ISoundCollection Sounds { get; } = new SoundCollection();

    public IReadOnlyCollection<PropRenderEntry> Props => PropEntries.Values;
    public IReadOnlyCollection<SplineRenderEntry> Splines =>
        ActiveSplineNetwork is null ? Array.Empty<SplineRenderEntry>() : ActiveSplineNetwork.Entries.Values;
    public IReadOnlyCollection<JunctionRenderEntry> Junctions =>
        ActiveSplineNetwork is null ? Array.Empty<JunctionRenderEntry>() : ActiveSplineNetwork.JunctionEntries.Values;

    public bool TryGetSplineEntry(string splineId, out SplineRenderEntry? entry)
    {
        if (ActiveSplineNetwork is not null
            && !string.IsNullOrEmpty(splineId)
            && ActiveSplineNetwork.Entries.TryGetValue(splineId, out SplineRenderEntry? found))
        {
            entry = found;
            return true;
        }

        entry = null;
        return false;
    }

    public EditorWorld(WorldBuilder builder)
        : base(new PluginLoadContext(typeof(EditorWorld).Assembly.Location), builder)
    {
        AppContext.Children.Add(WorldContext);
        InitializeOverlayModels();
    }

    public void ClearWorldContents()
    {
        DetachAllPersistentOverlays();
        ClearDynamicNetworkOverlays();
        ClearSplineCursorOverlays();

        foreach (Chunk chunk in Chunks)
        {
            chunk.Network.Clear();
        }

        if (ActiveSplineNetwork is not null)
        {
            ActiveSplineNetwork.Dispose();
            ActiveSplineNetwork = null;
        }

        foreach (Chunk chunk in Chunks)
        {
            foreach (TransformedModel model in chunk.Models)
            {
                if (model is CollidableTransformedModel collidable)
                {
                    collidable.Dispose();
                }
            }

            chunk.Models.Clear();
        }

        PropEntries.Clear();
        BackgroundModels.Clear();
        GridChunks.Clear();
        LastGridCameraChunk = null;
        LastGridVisible = false;
        ReleaseAllModelBundles();
        LastModelsSignature = string.Empty;
        LastNetworkSignature = string.Empty;
        LastNetworkOverlayStateKey = string.Empty;
    }

    private void ReleaseAllModelBundles()
    {
        List<string> bundleKeys = new();
        foreach (IModelBundle bundle in ModelsStore.Bundles)
        {
            bundleKeys.Add(bundle.Key);
        }

        foreach (string key in bundleKeys)
        {
            ModelsStore.ReleaseBundle(key);
        }
    }

    public void RebuildFromProject(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        ClearWorldContents();
        Location = project.WorldInfoFilePath;
        BaseDirectory = project.WorldDirectory;

        EditorModelLoader.LoadProjectModels(project, GraphicsHost, PhysicsHost, ErrorCollector, ModelsStore);
        LastModelsSignature = ComputeModelsSignature(project);

        ApplyEnvironmentAndLighting(project);

        DefaultCameraPose = WorldCoordinateHelper.ToWorldPose(project.Placement.Camera.Pose);
        RebuildBackgroundModels(project);

        foreach (ChunkPropPlacement prop in project.Placement.Props)
        {
            AddOrReplacePropInternal(prop);
        }

        RebuildSplineNetworkInternal(project);
        Chunks.SetCameraChunk(Camera.WorldPose.Chunk, Options.SimulationChunkCount);
    }

    public void SyncFromProjectIncremental(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        string sig = ComputeModelsSignature(project);
        if (!string.Equals(sig, LastModelsSignature, StringComparison.Ordinal)
            || !string.Equals(Location, project.WorldInfoFilePath, StringComparison.Ordinal))
        {
            RebuildFromProject(project);
            return;
        }

        ApplyEnvironmentAndLighting(project);
        DefaultCameraPose = WorldCoordinateHelper.ToWorldPose(project.Placement.Camera.Pose);
        RebuildBackgroundModels(project);

        HashSet<string> incomingIds = new(StringComparer.Ordinal);
        foreach (ChunkPropPlacement prop in project.Placement.Props)
        {
            incomingIds.Add(prop.Id);
            if (PropEntries.TryGetValue(prop.Id, out PropRenderEntry? existing))
            {
                if (!string.Equals(existing.Placement.ModelKey, prop.ModelKey, StringComparison.Ordinal))
                {
                    AddOrReplaceProp(prop);
                }
                else
                {
                    UpdatePropPose(prop);
                }
            }
            else
            {
                AddOrReplacePropInternal(prop);
            }
        }

        List<string> toRemove = new();
        foreach (string existingId in PropEntries.Keys)
        {
            if (!incomingIds.Contains(existingId))
            {
                toRemove.Add(existingId);
            }
        }

        foreach (string remId in toRemove)
        {
            RemoveProp(remId);
        }

        string networkSig = ComputeNetworkSignature(project);
        if (!string.Equals(networkSig, LastNetworkSignature, StringComparison.Ordinal))
        {
            RebuildSplineNetworkInternal(project);
        }

        Chunks.SetCameraChunk(Camera.WorldPose.Chunk, Options.SimulationChunkCount);
    }

    private void RebuildSplineNetworkInternal(WorldProject project)
    {
        ClearDynamicNetworkOverlays();

        foreach (Chunk chunk in Chunks)
        {
            chunk.Network.Clear();
        }

        if (ActiveSplineNetwork is not null)
        {
            ActiveSplineNetwork.Dispose();
            ActiveSplineNetwork = null;
        }

        ActiveSplineNetwork = EditorSplineNetworkBuilder.Build(
            project,
            this,
            GraphicsHost,
            PhysicsHost,
            ModelsStore,
            ErrorCollector);
        LastNetworkSignature = ComputeNetworkSignature(project);
        LastNetworkOverlayStateKey = string.Empty;

        if (!CurrentNormalVisible)
        {
            ApplyNormalVisibility(false);
        }
    }

    private void RebuildBackgroundModels(WorldProject project)
    {
        BackgroundModels.Clear();
        foreach (string bgKey in project.Placement.BackgroundModels)
        {
            if (ModelsStore.TryGetModel(bgKey, out ModelResourceSet bgRes))
            {
                BackgroundModels.Add(new TransformedModel(bgRes, Pose.Identity) { IsVisible = CurrentNormalVisible });
            }
            else
            {
                ErrorCollector.Report(new TxDiagnostics.Error(
                    TxDiagnostics.ErrorLevel.Warning,
                    $"背景モデル '{bgKey}' が Models に存在しません。",
                    project.Placement.RelativePath));
            }
        }
    }

    public void ApplyEnvironmentAndLighting(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        DirectionalLightModel dl = project.Placement.DirectionalLight;
        Vector3 dir = new((float)dl.DirectionX, (float)dl.DirectionY, (float)dl.DirectionZ);
        if (dir.LengthSquared() < 1e-6f)
        {
            dir = -Vector3.UnitY;
        }
        else
        {
            dir = Vector3.Normalize(dir);
        }

        DirectionalLight = new TxDirectionalLight
        {
            Color = ParseColorRgb(dl.ColorHex, Vector3.One),
            Direction = dir,
            Intensity = (float)dl.Intensity,
        };

        string? envRel = project.Placement.EnvironmentPath;
        if (!string.IsNullOrWhiteSpace(envRel))
        {
            string normalized = WorldProject.NormalizeRelativePath(envRel);
            if (project.Environments.TryGetValue(normalized, out EnvironmentProfileDocument? envDoc))
            {
                DefaultEnvironment = ToRuntimeEnvironment(envDoc);
                return;
            }
        }

        DefaultEnvironment = EnvironmentProfile.Default;
    }

    public bool UpdatePropPose(ChunkPropPlacement updatedProp)
    {
        ArgumentNullException.ThrowIfNull(updatedProp);

        if (!PropEntries.TryGetValue(updatedProp.Id, out PropRenderEntry? entry))
        {
            return false;
        }

        WorldPoseDegreesModel normalized = new WorldPoseDegreesModel(updatedProp.Chunk, updatedProp.Pose).Normalized();
        ChunkIndex targetChunk = new(normalized.Chunk.X, normalized.Chunk.Z);
        Pose targetPose = WorldCoordinateHelper.ToLocalPose(normalized);

        if (entry.ChunkIndex == targetChunk)
        {
            entry.Model.Pose = targetPose;
            entry.Placement = updatedProp with { Chunk = normalized.Chunk, Pose = normalized.LocalPose };
            return true;
        }

        // Crossed a 250m chunk boundary: relocate model into destination chunk
        if (Chunks.TryGetValue(entry.ChunkIndex, out Chunk? oldChunk))
        {
            oldChunk.Models.Remove(entry.Model);
        }

        Chunk newChunk = Chunks.GetOrAdd(targetChunk);
        entry.Model.Pose = targetPose;
        if (entry.Model is CollidableTransformedModel collidable)
        {
            collidable.SetFromCamera(targetChunk - Camera.WorldPose.Chunk);
        }

        newChunk.Models.Add(entry.Model);
        entry.ChunkIndex = targetChunk;
        entry.Placement = updatedProp with { Chunk = normalized.Chunk, Pose = normalized.LocalPose };
        return true;
    }

    public void AddOrReplaceProp(ChunkPropPlacement prop)
    {
        RemoveProp(prop.Id);
        AddOrReplacePropInternal(prop);
    }

    public void RemoveProp(string propId)
    {
        if (!PropEntries.TryGetValue(propId, out PropRenderEntry? entry))
        {
            return;
        }

        if (Chunks.TryGetValue(entry.ChunkIndex, out Chunk? chunk))
        {
            chunk.Models.Remove(entry.Model);
        }

        if (entry.Model is CollidableTransformedModel collidable)
        {
            collidable.Dispose();
        }

        PropEntries.Remove(propId);
    }

    private void AddOrReplacePropInternal(ChunkPropPlacement prop)
    {
        WorldPoseDegreesModel normalized = new WorldPoseDegreesModel(prop.Chunk, prop.Pose).Normalized();
        ChunkIndex chunkIdx = new(normalized.Chunk.X, normalized.Chunk.Z);
        Pose pose = WorldCoordinateHelper.ToLocalPose(normalized);

        bool hasLoadedModel = ModelsStore.TryGetModel(prop.ModelKey, out ModelResourceSet found);
        ModelResourceSet resource = hasLoadedModel
            ? found
            : ModelResourceSet.Empty();

        if (!hasLoadedModel && !string.IsNullOrWhiteSpace(prop.ModelKey))
        {
            ErrorCollector.Report(new TxDiagnostics.Error(
                TxDiagnostics.ErrorLevel.Warning,
                $"配置プロップ '{prop.Id}' のモデルキー '{prop.ModelKey}' が読込済み Models に見つかりません。",
                prop.Id));
        }

        TransformedModel model = StaticTransformedModel.CreateStaticOrNonCollision(PhysicsHost, resource, pose);
        model.IsVisible = CurrentNormalVisible;
        if (model is CollidableTransformedModel collidable)
        {
            collidable.SetFromCamera(chunkIdx - Camera.WorldPose.Chunk);
        }

        BoundingBox bounds = resource.Model.BoundingBox;
        if ((bounds.Max - bounds.Min).LengthSquared() < 1e-4f)
        {
            bounds = new BoundingBox(new Vector3(-0.75f, 0f, -0.75f), new Vector3(0.75f, 1.5f, 0.75f));
        }

        Chunk chunk = Chunks.GetOrAdd(chunkIdx);
        chunk.Models.Add(model);

        PropEntries[prop.Id] = new PropRenderEntry(
            prop with { Chunk = normalized.Chunk, Pose = normalized.LocalPose },
            chunkIdx,
            model,
            bounds);
    }

    public override void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Disposed = true;

        ClearWorldContents();

        foreach (OverlayTransformedModel overlay in PersistentOverlayHandles)
        {
            overlay.Resource.Model.Dispose();
        }

        PersistentOverlayHandles.Clear();
        ChunkGridModel?.Dispose();
        ChunkGridModel = null;
        FreePortMarkerModel?.Dispose();
        FreePortMarkerModel = null;
        ConnectedPortMarkerModel?.Dispose();
        ConnectedPortMarkerModel = null;
        SelectedPortMarkerModel?.Dispose();
        SelectedPortMarkerModel = null;
        AnchorFlagModel?.Dispose();
        AnchorFlagModel = null;
        SplineCursorCenterMarkerModel?.Dispose();
        SplineCursorCenterMarkerModel = null;
        SplineCursorLanePointMarkerModel?.Dispose();
        SplineCursorLanePointMarkerModel = null;

        base.Dispose();
    }

    private static EnvironmentProfile ToRuntimeEnvironment(EnvironmentProfileDocument doc)
    {
        return new EnvironmentProfile
        {
            IBL = new IBLProfile
            {
                Intensity = doc.Ibl.Intensity,
                Saturation = doc.Ibl.Saturation,
            },
            Exposure = new ExposureProfile
            {
                Key = doc.Exposure.Key,
                Min = doc.Exposure.Min,
                Max = doc.Exposure.Max,
                DarkAdaptationSpeed = doc.Exposure.DarkAdaptationSpeed,
                LightAdaptationSpeed = doc.Exposure.LightAdaptationSpeed,
            },
            ToneMap = new ToneMapProfile
            {
                Contrast = doc.ToneMap.Contrast,
                Shoulder = doc.ToneMap.Shoulder,
                MaxLuminance = doc.ToneMap.MaxLuminance,
                MidtoneScale = doc.ToneMap.MidtoneScale,
            },
            Bloom = new BloomProfile
            {
                Threshold = doc.Bloom.Threshold,
                Intensity = doc.Bloom.Intensity,
                Scatter = doc.Bloom.Scatter,
                SoftKnee = doc.Bloom.SoftKnee,
                Tint = ParseColorRgb(doc.Bloom.TintHex, Vector3.One),
            },
        };
    }

    private static Vector3 ParseColorRgb(string? hex, Vector3 fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            System.Drawing.Color c = System.Drawing.ColorTranslator.FromHtml(hex);
            return TxExtensionsColor.ToVector3(c);
        }
        catch
        {
            return fallback;
        }
    }
}
