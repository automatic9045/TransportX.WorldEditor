using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using BepuPhysics.Constraints;
using TransportX.Collections;
using TransportX.Diagnostics;
using TransportX.Extensions.Mathematics;
using TransportX.Extensions.Network.Elements;
using TransportX.Extensions.Network.Paths;
using TransportX.Extensions.Utilities;
using TransportX.Mathematics;
using TransportX.Network;
using TransportX.Physics;
using TransportX.Rendering;
using TransportX.Rendering.Backend;
using TransportX.Rendering.Procedural;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Worlds;

/// <summary>
/// Runtime world coordinates of a <see cref="SplineBase"/> inlet or outlet port for viewport overlays and picking.
/// </summary>
public readonly record struct SplinePortWorldLocation(
    PortReferenceModel PortRef,
    ChunkIndex Chunk,
    Vector3 LocalPosition,
    bool IsConnected);

/// <summary>
/// Runtime world coordinates of a resolved <c>out var s</c> anchor marker along a built spline.
/// </summary>
public readonly record struct SplineAnchorWorldLocation(
    string AnchorId,
    double S,
    ChunkIndex Chunk,
    Vector3 LocalPosition);

/// <summary>
/// Projected cursor probe along a selected spline together with corresponding points on every lane path.
/// </summary>
public readonly record struct SplineCursorProbeResult(
    string SplineId,
    float S,
    float TotalLength,
    WorldPose CenterWorldPose,
    IReadOnlyList<WorldPose> LanePathWorldPoses);

/// <summary>
/// Runtime metadata pairing a placed <see cref="SplinePlacementNode"/> with its built <see cref="SplineBase"/> segments.
/// </summary>
public sealed class SplineRenderEntry
{
    public SplinePlacementNode Node { get; }
    public IReadOnlyList<SplineBase> BuiltSegments { get; }
    public float TotalLength { get; }
    public IReadOnlyDictionary<string, double> ResolvedAnchors { get; }
    public IReadOnlyList<SplinePortWorldLocation> Ports { get; internal set; }
    public IReadOnlyList<SplineAnchorWorldLocation> Anchors { get; }
    public ChunkIndex PrimaryChunk { get; }
    public IReadOnlyList<Vector3> PrimaryChunkCenterlinePoints { get; }

    public SplineRenderEntry(
        SplinePlacementNode node,
        IReadOnlyList<SplineBase> builtSegments,
        float totalLength,
        IReadOnlyDictionary<string, double> resolvedAnchors,
        IReadOnlyList<SplinePortWorldLocation> ports,
        IReadOnlyList<SplineAnchorWorldLocation> anchors,
        ChunkIndex primaryChunk,
        IReadOnlyList<Vector3> primaryChunkCenterlinePoints)
    {
        Node = node;
        BuiltSegments = builtSegments;
        TotalLength = totalLength;
        ResolvedAnchors = resolvedAnchors;
        Ports = ports;
        Anchors = anchors;
        PrimaryChunk = primaryChunk;
        PrimaryChunkCenterlinePoints = primaryChunkCenterlinePoints;
    }
}

/// <summary>
/// Runtime metadata pairing a placed <see cref="JunctionPlacementNode"/> with its built <see cref="Junction"/> element.
/// </summary>
public sealed class JunctionRenderEntry
{
    public JunctionPlacementNode Node { get; }
    public Junction BuiltJunction { get; }
    public ChunkIndex PrimaryChunk { get; }
    public Vector3 LocalOrigin { get; }
    public BoundingBox LocalBounds { get; }
    public IReadOnlyList<SplinePortWorldLocation> Ports { get; internal set; }
    public IReadOnlyList<IReadOnlyList<Vector3>> PrimaryChunkPathPolylines { get; }
    public IReadOnlyList<IReadOnlyList<Vector3>> PrimaryChunkCurvePolylines { get; }

    public JunctionRenderEntry(
        JunctionPlacementNode node,
        Junction builtJunction,
        ChunkIndex primaryChunk,
        Vector3 localOrigin,
        BoundingBox localBounds,
        IReadOnlyList<SplinePortWorldLocation> ports,
        IReadOnlyList<IReadOnlyList<Vector3>> primaryChunkPathPolylines,
        IReadOnlyList<IReadOnlyList<Vector3>> primaryChunkCurvePolylines)
    {
        Node = node;
        BuiltJunction = builtJunction;
        PrimaryChunk = primaryChunk;
        LocalOrigin = localOrigin;
        LocalBounds = localBounds;
        Ports = ports;
        PrimaryChunkPathPolylines = primaryChunkPathPolylines;
        PrimaryChunkCurvePolylines = primaryChunkCurvePolylines;
    }
}

/// <summary>
/// Owns all procedural GPU/physics resources allocated while building the live network preview.
/// </summary>
public sealed class BuiltSplineNetworkResult : IDisposable
{
    private readonly List<NetworkElement> OwnedNetworkElements = new();
    private readonly List<ModelResourceSet> OwnedProceduralResources = new();
    private readonly List<ID3D11ShaderResourceView> CreatedTextures = new();
    private bool Disposed;

    public Dictionary<string, SplineRenderEntry> Entries { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JunctionRenderEntry> JunctionEntries { get; } = new(StringComparer.Ordinal);

    internal void TrackNetworkElement(NetworkElement element) => OwnedNetworkElements.Add(element);
    internal void TrackProceduralResource(ModelResourceSet resource) => OwnedProceduralResources.Add(resource);
    internal void TrackTexture(ID3D11ShaderResourceView texture) => CreatedTextures.Add(texture);

    public void Dispose()
    {
        if (Disposed)
        {
            return;
        }

        Disposed = true;

        // Dispose network elements once here (frees StaticTransformedModel handles and ILanePath debug models);
        // EditorWorld clears chunk.Network before calling this so WorldBase.Chunks.Dispose never double-disposes.
        foreach (NetworkElement element in OwnedNetworkElements)
        {
            element.Dispose();
        }

        OwnedNetworkElements.Clear();

        foreach (ModelResourceSet resource in OwnedProceduralResources)
        {
            resource.Dispose();
        }

        OwnedProceduralResources.Clear();

        foreach (ID3D11ShaderResourceView tex in CreatedTextures)
        {
            tex.Dispose();
        }

        CreatedTextures.Clear();
    }
}
