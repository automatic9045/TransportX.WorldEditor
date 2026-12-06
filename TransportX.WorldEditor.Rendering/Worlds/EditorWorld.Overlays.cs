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

public sealed partial class EditorWorld
{
    private void InitializeOverlayModels()
    {
        Vortice.Direct3D11.ID3D11Device device = GraphicsHost.Device;

        ChunkGridModel = EditorWireframeBuilder.CreateChunkGrid(device);

        Material selMat = Material.Default();
        selMat.Name = "SelectionBox";
        BoundingBox initialBounds = new(new Vector3(-0.5f), new Vector3(0.5f));
        WireframeDebugModel selBox = EditorWireframeBuilder.CreateBoundingBox(device, selMat, initialBounds.Min, initialBounds.Max);
        selBox.Color = new Vector4(1f, 0.92f, 0.2f, 1f);
        LastSelectionBounds = initialBounds;
        SelectionBoxOverlay = new OverlayTransformedModel(selBox, Pose.Identity) { IsVisible = false };

        WireframeDebugModel gx = EditorWireframeBuilder.CreateAxisArrow(device, Vector3.UnitX, new Vector4(1f, 0.22f, 0.22f, 1f), ViewportPickingAndGizmoService.TranslateAxisLength);
        WireframeDebugModel gy = EditorWireframeBuilder.CreateAxisArrow(device, Vector3.UnitY, new Vector4(0.25f, 0.95f, 0.35f, 1f), ViewportPickingAndGizmoService.TranslateAxisLength);
        WireframeDebugModel gz = EditorWireframeBuilder.CreateAxisArrow(device, Vector3.UnitZ, new Vector4(0.25f, 0.55f, 1.0f, 1f), ViewportPickingAndGizmoService.TranslateAxisLength);
        WireframeDebugModel ry = EditorWireframeBuilder.CreateRotationRing(device, Vector3.UnitY, new Vector4(0.35f, 0.9f, 1.0f, 1f));
        WireframeDebugModel cursor = EditorWireframeBuilder.CreatePlacementCursor(device, new Vector4(0.3f, 1.0f, 0.7f, 0.9f));

        TranslateXOverlay = new OverlayTransformedModel(gx, Pose.Identity) { IsVisible = false };
        TranslateYOverlay = new OverlayTransformedModel(gy, Pose.Identity) { IsVisible = false };
        TranslateZOverlay = new OverlayTransformedModel(gz, Pose.Identity) { IsVisible = false };
        RotateYOverlay = new OverlayTransformedModel(ry, Pose.Identity) { IsVisible = false };
        PlacementCursorOverlay = new OverlayTransformedModel(cursor, Pose.Identity) { IsVisible = false };

        FreePortMarkerModel = EditorWireframeBuilder.CreatePortMarker(device, new Vector4(0.25f, 1.0f, 0.45f, 1f));
        ConnectedPortMarkerModel = EditorWireframeBuilder.CreatePortMarker(device, new Vector4(0.35f, 0.85f, 1.0f, 0.9f), 0.65f);
        SelectedPortMarkerModel = EditorWireframeBuilder.CreatePortMarker(device, new Vector4(1.0f, 0.92f, 0.2f, 1f), 1.05f);
        SelectedPortMarkerModel.DebugName = "SelectedPortMarker";
        AnchorFlagModel = EditorWireframeBuilder.CreateAnchorMarker(device, new Vector4(1.0f, 0.78f, 0.18f, 1f));
        SplineCursorCenterMarkerModel = EditorWireframeBuilder.CreateSplinePointMarker(device, new Vector4(0.15f, 0.95f, 1.0f, 1f), 0.55f);
        SplineCursorLanePointMarkerModel = EditorWireframeBuilder.CreateSplinePointMarker(device, new Vector4(1.0f, 0.35f, 0.85f, 1f), 0.38f);

        PersistentOverlayHandles.Add(SelectionBoxOverlay);
        PersistentOverlayHandles.Add(TranslateXOverlay);
        PersistentOverlayHandles.Add(TranslateYOverlay);
        PersistentOverlayHandles.Add(TranslateZOverlay);
        PersistentOverlayHandles.Add(RotateYOverlay);
        PersistentOverlayHandles.Add(PlacementCursorOverlay);
    }

    public void UpdateOverlays(
        string? selectedPropId,
        EditorToolMode toolMode,
        GizmoAxis activeOrHoveredAxis,
        ViewportOverlayFlags overlayFlags,
        Vector3? placementCursorWorldPos,
        ChunkIndex cameraChunk)
    {
        UpdateOverlays(
            selectedPropId,
            null,
            null,
            toolMode,
            activeOrHoveredAxis,
            overlayFlags,
            placementCursorWorldPos,
            cameraChunk);
    }

    public void UpdateOverlays(
        string? selectedPropId,
        string? selectedSplineId,
        PortReferenceModel? pendingConnectPort,
        EditorToolMode toolMode,
        GizmoAxis activeOrHoveredAxis,
        ViewportOverlayFlags overlayFlags,
        Vector3? placementCursorWorldPos,
        ChunkIndex cameraChunk,
        string? selectedJunctionId = null,
        SplineCursorProbeResult? splineCursorProbe = null)
    {
        bool showNormal = overlayFlags.HasFlag(ViewportOverlayFlags.Normal);
        bool showNetwork = overlayFlags.HasFlag(ViewportOverlayFlags.Network);
        bool showGrid = overlayFlags.HasFlag(ViewportOverlayFlags.ChunkGrid);
        bool showGizmos = overlayFlags.HasFlag(ViewportOverlayFlags.Gizmos);
        bool showAnchors = overlayFlags.HasFlag(ViewportOverlayFlags.Anchors);

        // Sync Camera VisualLayers for TransportX DebugPass:
        // Network controls TransportX ILanePath debug drawing exclusively,
        // while editor wireframe overlays render via Traffic so Grid/Gizmos/Anchors stay independent.
        ICamera.VisualLayers layers = ICamera.VisualLayers.None;
        if (showNormal)
        {
            layers |= ICamera.VisualLayers.Normal;
        }

        if (overlayFlags.HasFlag(ViewportOverlayFlags.Colliders))
        {
            layers |= ICamera.VisualLayers.Colliders;
        }

        if (showNetwork)
        {
            layers |= ICamera.VisualLayers.Network;
        }

        if (showGrid
            || showGizmos
            || showAnchors
            || showNetwork
            || splineCursorProbe.HasValue
            || toolMode == EditorToolMode.ConnectPort)
        {
            layers |= ICamera.VisualLayers.Traffic;
        }

        Camera.VisibleLayers = layers;

        RefreshNormalVisibility(showNormal);
        RefreshGridChunks(cameraChunk, showGrid);
        RefreshDynamicNetworkOverlays(selectedSplineId, selectedJunctionId, pendingConnectPort, overlayFlags, toolMode);
        RefreshSplineCursorOverlays(splineCursorProbe);
        DetachAllPersistentOverlays();

        if (!overlayFlags.HasFlag(ViewportOverlayFlags.Gizmos))
        {
            return;
        }

        if (selectedPropId is not null && PropEntries.TryGetValue(selectedPropId, out PropRenderEntry? entry))
        {
            Chunk chunk = Chunks.GetOrAdd(entry.ChunkIndex);

            // Selection OBB outline placed cleanly around prop bounds
            if (SelectionBoxOverlay is not null)
            {
                Vector3 size = entry.LocalBounds.Max - entry.LocalBounds.Min;
                if (size.LengthSquared() < 1e-4f)
                {
                    size = new Vector3(1.5f, 1.5f, 1.5f);
                }

                // Position SelectionBox at center of bounds (wireframe unit box fallback scaled/replaced)
                ReplaceSelectionBoxGeometry(entry.LocalBounds);
                SelectionBoxOverlay.Pose = entry.Model.Pose;
                SelectionBoxOverlay.IsVisible = true;
                chunk.Models.Add(SelectionBoxOverlay);
            }

            if (toolMode == EditorToolMode.Translate)
            {
                Pose gizmoPose = new(entry.Model.Pose.Position);
                UpdateGizmoAxisOverlay(chunk, TranslateXOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.X ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(1f, 0.22f, 0.22f, 1f));
                UpdateGizmoAxisOverlay(chunk, TranslateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Y ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.95f, 0.35f, 1f));
                UpdateGizmoAxisOverlay(chunk, TranslateZOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Z ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.55f, 1.0f, 1f));
            }
            else if (toolMode == EditorToolMode.Rotate)
            {
                Pose gizmoPose = new(entry.Model.Pose.Position);
                UpdateGizmoAxisOverlay(chunk, RotateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Yaw ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.35f, 0.9f, 1.0f, 1f));
            }
        }
        else if (selectedSplineId is not null
            && ActiveSplineNetwork is not null
            && ActiveSplineNetwork.Entries.TryGetValue(selectedSplineId, out SplineRenderEntry? splineEntry)
            && splineEntry.Node.Origin.Kind == SplineOriginKind.ChunkPose)
        {
            WorldPose originWp = WorldCoordinateHelper.ToWorldPose(splineEntry.Node.Origin.Chunk, splineEntry.Node.Origin.Pose);
            Chunk originChunk = Chunks.GetOrAdd(originWp.Chunk);
            Pose gizmoPose = new(originWp.Pose.Position);

            if (toolMode == EditorToolMode.Translate)
            {
                UpdateGizmoAxisOverlay(originChunk, TranslateXOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.X ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(1f, 0.22f, 0.22f, 1f));
                UpdateGizmoAxisOverlay(originChunk, TranslateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Y ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.95f, 0.35f, 1f));
                UpdateGizmoAxisOverlay(originChunk, TranslateZOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Z ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.55f, 1.0f, 1f));
            }
            else if (toolMode == EditorToolMode.Rotate)
            {
                UpdateGizmoAxisOverlay(originChunk, RotateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Yaw ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.35f, 0.9f, 1.0f, 1f));
            }
        }
        else if (selectedJunctionId is not null
            && ActiveSplineNetwork is not null
            && ActiveSplineNetwork.JunctionEntries.TryGetValue(selectedJunctionId, out JunctionRenderEntry? junctionEntry)
            && junctionEntry.Node.Origin.Kind == JunctionOriginKind.ChunkPose)
        {
            WorldPose originWp = WorldCoordinateHelper.ToWorldPose(junctionEntry.Node.Origin.Chunk, junctionEntry.Node.Origin.Pose);
            Chunk originChunk = Chunks.GetOrAdd(originWp.Chunk);
            Pose gizmoPose = new(originWp.Pose.Position);

            if (toolMode == EditorToolMode.Translate)
            {
                UpdateGizmoAxisOverlay(originChunk, TranslateXOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.X ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(1f, 0.22f, 0.22f, 1f));
                UpdateGizmoAxisOverlay(originChunk, TranslateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Y ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.95f, 0.35f, 1f));
                UpdateGizmoAxisOverlay(originChunk, TranslateZOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Z ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.25f, 0.55f, 1.0f, 1f));
            }
            else if (toolMode == EditorToolMode.Rotate)
            {
                UpdateGizmoAxisOverlay(originChunk, RotateYOverlay, gizmoPose,
                    activeOrHoveredAxis == GizmoAxis.Yaw ? new Vector4(1f, 0.95f, 0.25f, 1f) : new Vector4(0.35f, 0.9f, 1.0f, 1f));
            }
        }

        if ((toolMode == EditorToolMode.PlaceProp || toolMode == EditorToolMode.PlaceSpline || toolMode == EditorToolMode.PlaceJunction)
            && placementCursorWorldPos.HasValue
            && PlacementCursorOverlay is not null)
        {
            Chunk camChunk = Chunks.GetOrAdd(cameraChunk);
            PlacementCursorOverlay.Pose = new Pose(placementCursorWorldPos.Value);
            PlacementCursorOverlay.IsVisible = true;
            camChunk.Models.Add(PlacementCursorOverlay);
        }
    }

    private void RefreshNormalVisibility(bool showNormal)
    {
        CurrentNormalVisible = showNormal;
        if (LastNormalVisible == showNormal)
        {
            return;
        }

        LastNormalVisible = showNormal;
        ApplyNormalVisibility(showNormal);
    }

    private void ApplyNormalVisibility(bool showNormal)
    {
        foreach (TransformedModel bgModel in BackgroundModels)
        {
            bgModel.IsVisible = showNormal;
        }

        foreach (Chunk chunk in Chunks)
        {
            foreach (TransformedModel model in chunk.Models)
            {
                if (model is not OverlayTransformedModel)
                {
                    model.IsVisible = showNormal;
                }
            }

            foreach (NetworkElement element in chunk.Network)
            {
                foreach (TransformedModel model in element.Models)
                {
                    model.IsVisible = showNormal;
                }
            }
        }
    }

    private void RefreshDynamicNetworkOverlays(
        string? selectedSplineId,
        string? selectedJunctionId,
        PortReferenceModel? pendingConnectPort,
        ViewportOverlayFlags overlayFlags,
        EditorToolMode toolMode)
    {
        bool showNetwork = overlayFlags.HasFlag(ViewportOverlayFlags.Network);
        bool showGizmos = overlayFlags.HasFlag(ViewportOverlayFlags.Gizmos);
        bool isConnectPortTool = toolMode == EditorToolMode.ConnectPort;
        bool showPorts = showNetwork || isConnectPortTool;
        bool showAnchors = overlayFlags.HasFlag(ViewportOverlayFlags.Anchors);
        string pendingKey = pendingConnectPort is not null
            ? $"{pendingConnectPort.ElementId}:{(int)pendingConnectPort.Kind}:{pendingConnectPort.PortKey}"
            : string.Empty;
        string stateKey = $"{LastNetworkSignature}|{selectedSplineId}|{selectedJunctionId}|{pendingKey}|{showGizmos}|{showPorts}|{showAnchors}|{isConnectPortTool}";
        if (string.Equals(stateKey, LastNetworkOverlayStateKey, StringComparison.Ordinal))
        {
            return;
        }

        LastNetworkOverlayStateKey = stateKey;
        ClearDynamicNetworkOverlays();

        if (ActiveSplineNetwork is null)
        {
            return;
        }

        foreach (SplineRenderEntry entry in ActiveSplineNetwork.Entries.Values)
        {
            bool isSelected = string.Equals(entry.Node.Id, selectedSplineId, StringComparison.Ordinal);

            AddPortOverlayMarkers(entry.Ports, isSelected, showPorts, showGizmos, isConnectPortTool, pendingConnectPort);

            if (isSelected && showGizmos && 1 < entry.PrimaryChunkCenterlinePoints.Count)
            {
                WireframeDebugModel highlightModel = EditorWireframeBuilder.CreatePolyline(
                    GraphicsHost.Device,
                    entry.PrimaryChunkCenterlinePoints,
                    new Vector4(1f, 0.92f, 0.2f, 1f));
                OwnedDynamicNetworkHighlightModels.Add(highlightModel);
                Chunk chunk = Chunks.GetOrAdd(entry.PrimaryChunk);
                OverlayTransformedModel handle = new(highlightModel, Pose.Identity) { IsVisible = true };
                chunk.Models.Add(handle);
                DynamicNetworkOverlays.Add((chunk, handle));
            }

            if (isSelected && showAnchors && AnchorFlagModel is not null)
            {
                foreach (SplineAnchorWorldLocation anchor in entry.Anchors)
                {
                    Chunk chunk = Chunks.GetOrAdd(anchor.Chunk);
                    OverlayTransformedModel handle = new(AnchorFlagModel, new Pose(anchor.LocalPosition)) { IsVisible = true };
                    chunk.Models.Add(handle);
                    DynamicNetworkOverlays.Add((chunk, handle));
                }
            }
        }

        foreach (JunctionRenderEntry entry in ActiveSplineNetwork.JunctionEntries.Values)
        {
            bool isSelected = string.Equals(entry.Node.Id, selectedJunctionId, StringComparison.Ordinal);

            AddPortOverlayMarkers(entry.Ports, isSelected, showPorts, showGizmos, isConnectPortTool, pendingConnectPort);

            if (isSelected && showGizmos)
            {
                Chunk chunk = Chunks.GetOrAdd(entry.PrimaryChunk);
                bool hasPolylines = false;

                foreach (IReadOnlyList<Vector3> pathPoly in entry.PrimaryChunkPathPolylines)
                {
                    if (1 < pathPoly.Count)
                    {
                        hasPolylines = true;
                        WireframeDebugModel highlight = EditorWireframeBuilder.CreatePolyline(
                            GraphicsHost.Device,
                            pathPoly,
                            new Vector4(1f, 0.92f, 0.2f, 1f));
                        highlight.DebugName = "JunctionHighlight";
                        OwnedDynamicNetworkHighlightModels.Add(highlight);
                        OverlayTransformedModel handle = new(highlight, Pose.Identity) { IsVisible = true };
                        chunk.Models.Add(handle);
                        DynamicNetworkOverlays.Add((chunk, handle));
                    }
                }

                foreach (IReadOnlyList<Vector3> curvePoly in entry.PrimaryChunkCurvePolylines)
                {
                    if (1 < curvePoly.Count)
                    {
                        hasPolylines = true;
                        WireframeDebugModel highlight = EditorWireframeBuilder.CreatePolyline(
                            GraphicsHost.Device,
                            curvePoly,
                            new Vector4(1f, 0.72f, 0.2f, 1f));
                        highlight.DebugName = "JunctionHighlight";
                        OwnedDynamicNetworkHighlightModels.Add(highlight);
                        OverlayTransformedModel handle = new(highlight, Pose.Identity) { IsVisible = true };
                        chunk.Models.Add(handle);
                        DynamicNetworkOverlays.Add((chunk, handle));
                    }
                }

                if (!hasPolylines)
                {
                    Material mat = Material.Default();
                    mat.Name = "JunctionSelectionBox";
                    WireframeDebugModel box = EditorWireframeBuilder.CreateBoundingBox(
                        GraphicsHost.Device,
                        mat,
                        entry.LocalBounds.Min,
                        entry.LocalBounds.Max);
                    box.Color = new Vector4(1f, 0.92f, 0.2f, 1f);
                    box.DebugName = "JunctionHighlight";
                    OwnedDynamicNetworkHighlightModels.Add(box);
                    OverlayTransformedModel handle = new(box, entry.BuiltJunction.WorldPose.Pose) { IsVisible = true };
                    chunk.Models.Add(handle);
                    DynamicNetworkOverlays.Add((chunk, handle));
                }
            }
        }
    }

    private void AddPortOverlayMarkers(
        IReadOnlyList<SplinePortWorldLocation> ports,
        bool isSelected,
        bool showPorts,
        bool showGizmos,
        bool isConnectPortTool,
        PortReferenceModel? pendingConnectPort)
    {
        foreach (SplinePortWorldLocation port in ports)
        {
            if (showPorts)
            {
                WireframeDebugModel? baseModel = port.IsConnected ? ConnectedPortMarkerModel : FreePortMarkerModel;
                if (baseModel is not null)
                {
                    AttachDynamicOverlayModel(port.Chunk, new Pose(port.LocalPosition), baseModel);
                }
            }

            bool isPending = pendingConnectPort is not null && pendingConnectPort == port.PortRef;
            bool showSelectedPort = SelectedPortMarkerModel is not null
                && ((isSelected && showGizmos) || (isPending && (showGizmos || isConnectPortTool)));
            if (showSelectedPort)
            {
                AttachDynamicOverlayModel(port.Chunk, new Pose(port.LocalPosition), SelectedPortMarkerModel!);
            }
        }
    }

    private void AttachDynamicOverlayModel(ChunkIndex chunkIndex, Pose pose, WireframeDebugModel model)
    {
        Chunk chunk = Chunks.GetOrAdd(chunkIndex);
        OverlayTransformedModel handle = new(model, pose) { IsVisible = true };
        chunk.Models.Add(handle);
        DynamicNetworkOverlays.Add((chunk, handle));
    }

    private void ClearDynamicNetworkOverlays()
    {
        foreach ((Chunk chunk, OverlayTransformedModel handle) in DynamicNetworkOverlays)
        {
            chunk.Models.Remove(handle);
        }

        DynamicNetworkOverlays.Clear();

        foreach (IModel model in OwnedDynamicNetworkHighlightModels)
        {
            model.Dispose();
        }

        OwnedDynamicNetworkHighlightModels.Clear();
    }

    private void RefreshSplineCursorOverlays(SplineCursorProbeResult? probe)
    {
        ClearSplineCursorOverlays();
        if (!probe.HasValue)
        {
            return;
        }

        if (SplineCursorCenterMarkerModel is not null)
        {
            Chunk centerChunk = Chunks.GetOrAdd(probe.Value.CenterWorldPose.Chunk);
            OverlayTransformedModel centerHandle = new(SplineCursorCenterMarkerModel, new Pose(probe.Value.CenterWorldPose.Pose.Position))
            {
                IsVisible = true,
            };
            centerChunk.Models.Add(centerHandle);
            SplineCursorOverlays.Add((centerChunk, centerHandle));
        }

        if (SplineCursorLanePointMarkerModel is not null)
        {
            foreach (WorldPose laneWp in probe.Value.LanePathWorldPoses)
            {
                Chunk laneChunk = Chunks.GetOrAdd(laneWp.Chunk);
                OverlayTransformedModel laneHandle = new(SplineCursorLanePointMarkerModel, new Pose(laneWp.Pose.Position))
                {
                    IsVisible = true,
                };
                laneChunk.Models.Add(laneHandle);
                SplineCursorOverlays.Add((laneChunk, laneHandle));
            }
        }
    }

    private void ClearSplineCursorOverlays()
    {
        foreach ((Chunk chunk, OverlayTransformedModel handle) in SplineCursorOverlays)
        {
            chunk.Models.Remove(handle);
        }

        SplineCursorOverlays.Clear();
    }

    private void UpdateGizmoAxisOverlay(Chunk chunk, OverlayTransformedModel? overlay, Pose pose, Vector4 color)
    {
        if (overlay is null)
        {
            return;
        }

        if (overlay.Resource.Model is IDebugModel debugModel)
        {
            debugModel.Color = color;
        }

        overlay.Pose = pose;
        overlay.IsVisible = true;
        chunk.Models.Add(overlay);
    }

    private void ReplaceSelectionBoxGeometry(BoundingBox localBounds)
    {
        if (SelectionBoxOverlay is null)
        {
            return;
        }

        Vector3 min = localBounds.Min;
        Vector3 max = localBounds.Max;
        if ((max - min).LengthSquared() < 1e-4f)
        {
            min = new Vector3(-0.75f, 0f, -0.75f);
            max = new Vector3(0.75f, 1.5f, 0.75f);
        }
        else
        {
            min -= new Vector3(0.05f);
            max += new Vector3(0.05f);
        }

        BoundingBox desiredBounds = new(min, max);
        if (LastSelectionBounds.HasValue && LastSelectionBounds.Value == desiredBounds)
        {
            return;
        }

        LastSelectionBounds = desiredBounds;
        Material mat = Material.Default();
        mat.Name = "SelectionBox";
        WireframeDebugModel newBox = EditorWireframeBuilder.CreateBoundingBox(GraphicsHost.Device, mat, min, max);
        newBox.Color = new Vector4(1f, 0.92f, 0.2f, 1f);

        IModel oldModel = SelectionBoxOverlay.Resource.Model;
        SelectionBoxOverlay.Resource = new ModelResourceSet(newBox);
        oldModel.Dispose();
    }

    private void RefreshGridChunks(ChunkIndex cameraChunk, bool visible)
    {
        if (ChunkGridModel is null)
        {
            return;
        }

        if (LastGridCameraChunk.HasValue
            && LastGridCameraChunk.Value == cameraChunk
            && LastGridVisible == visible
            && LastGridDrawChunkCount == GridDrawChunkCount)
        {
            return;
        }

        LastGridCameraChunk = cameraChunk;
        LastGridVisible = visible;
        LastGridDrawChunkCount = GridDrawChunkCount;

        foreach (Chunk prev in GridChunks)
        {
            for (int i = prev.Models.Count - 1; 0 <= i; i--)
            {
                if (prev.Models[i] is OverlayTransformedModel ov && ReferenceEquals(ov.Resource.Model, ChunkGridModel))
                {
                    prev.Models.RemoveAt(i);
                }
            }
        }

        GridChunks.Clear();

        if (!visible)
        {
            return;
        }

        int radius = int.Max(0, GridDrawChunkCount - 1);
        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dz = -radius; dz <= radius; dz++)
            {
                ChunkIndex ci = cameraChunk + new ChunkIndex(dx, dz);
                Chunk chunk = Chunks.GetOrAdd(ci);
                chunk.Models.Add(new OverlayTransformedModel(ChunkGridModel, Pose.Identity) { IsVisible = true });
                GridChunks.Add(chunk);
            }
        }
    }

    private void DetachAllPersistentOverlays()
    {
        foreach (Chunk chunk in Chunks)
        {
            foreach (OverlayTransformedModel overlay in PersistentOverlayHandles)
            {
                chunk.Models.Remove(overlay);
            }
        }

        foreach (OverlayTransformedModel overlay in PersistentOverlayHandles)
        {
            overlay.IsVisible = false;
        }
    }
}
