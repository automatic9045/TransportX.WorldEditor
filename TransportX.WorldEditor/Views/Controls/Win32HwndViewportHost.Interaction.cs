using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using R3;
using TransportX.Cameras;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Verification;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Rendering.Worlds;
using TransportX.WorldEditor.Services;
using Vanara.PInvoke;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Views.Controls;

public sealed partial class Win32HwndViewportHost
{
    internal static bool TryMapGlobalShortcutKey(
        int virtualKey,
        bool ctrl,
        bool shift,
        out EditorGlobalShortcut shortcut)
    {
        if (ctrl && virtualKey == VK_S)
        {
            shortcut = shift ? EditorGlobalShortcut.SaveAll : EditorGlobalShortcut.Save;
            return true;
        }

        if (ctrl && !shift && virtualKey == VK_N)
        {
            shortcut = EditorGlobalShortcut.NewWorld;
            return true;
        }

        if (ctrl && !shift && virtualKey == VK_O)
        {
            shortcut = EditorGlobalShortcut.OpenWorld;
            return true;
        }

        if (ctrl && !shift && virtualKey == VK_Z)
        {
            shortcut = EditorGlobalShortcut.Undo;
            return true;
        }

        if (ctrl && !shift && virtualKey == VK_Y)
        {
            shortcut = EditorGlobalShortcut.Redo;
            return true;
        }

        if (virtualKey == VK_F5 && !shift)
        {
            shortcut = ctrl ? EditorGlobalShortcut.LaunchPlayer : EditorGlobalShortcut.Verify;
            return true;
        }

        shortcut = default;
        return false;
    }

    private void ResetPointerDragState()
    {
        IsLeftDown = false;
        IsRightDown = false;
        IsMiddleDown = false;
        IsDraggingGizmo = false;
        ActiveGizmoAxis = GizmoAxis.None;
        DraggingPropId = null;
        DraggingSplineId = null;
        DraggingJunctionId = null;
    }

    [SupportedOSPlatform("windows")]
    private void UpdateCaptureState()
    {
        if (!IsLeftDown && !IsRightDown && !IsMiddleDown)
        {
            User32.ReleaseCapture();
        }
    }

    private void OnLeftMouseDown(int pixelX, int pixelY)
    {
        if (Renderer is null || Workspace is null)
        {
            return;
        }

        ViewContext viewCtx = Renderer.CreateViewContext();
        ViewportRay ray = ViewportPickingAndGizmoService.CreateRay(
            pixelX,
            pixelY,
            Renderer.PixelWidth,
            Renderer.PixelHeight,
            viewCtx);

        EditorToolMode tool = Workspace.ActiveToolMode.Value;

        if (tool == EditorToolMode.PlaceProp)
        {
            string modelKey = Workspace.PlacementModelKey.Value;
            if (string.IsNullOrWhiteSpace(modelKey))
            {
                Workspace.LastStatusMessage.Value = "配置するモデルキーが選択されていません (先に Models.txt にモデルを追加してください)。";
                return;
            }

            WorldPoseDegreesModel placedPose = ViewportPickingAndGizmoService.SnapGroundPlacement(
                ray,
                Workspace.GridSnapMeters.Value,
                0f);
            Workspace.AddPropPlacement(modelKey, placedPose);
            return;
        }

        if (tool == EditorToolMode.PlaceSpline)
        {
            List<PortPickCandidate> freeSources = CollectPortCandidates(onlyFreeConnectSources: true, excludeElementId: null);
            PortPickHit? portHit = ViewportPickingAndGizmoService.PickNearestPort(ray, freeSources);
            if (portHit.HasValue)
            {
                if (portHit.Value.PortRef.Kind == PortTargetKind.JunctionPort
                    && !string.IsNullOrEmpty(portHit.Value.PortRef.PortKey))
                {
                    Workspace.AddChainedSplineFromJunctionPort(
                        portHit.Value.PortRef.ElementId,
                        portHit.Value.PortRef.PortKey,
                        Workspace.PlacementSplineTemplateKey.Value);
                    return;
                }

                Workspace.AddChainedSplineFromOutlet(
                    portHit.Value.PortRef.ElementId,
                    Workspace.PlacementSplineTemplateKey.Value);
                return;
            }

            WorldPoseDegreesModel placedPose = ViewportPickingAndGizmoService.SnapGroundPlacement(
                ray,
                Workspace.GridSnapMeters.Value,
                0f);
            Workspace.AddSplineAtChunkPose(Workspace.PlacementSplineTemplateKey.Value, placedPose);
            return;
        }

        if (tool == EditorToolMode.PlaceJunction)
        {
            string junctionTplKey = Workspace.PlacementJunctionTemplateKey.Value;
            if (string.IsNullOrWhiteSpace(junctionTplKey))
            {
                Workspace.LastStatusMessage.Value = "配置する JunctionTemplate が選択されていません (先にジャンクションテンプレートを作成してください)。";
                return;
            }

            List<PortPickCandidate> freeSources = CollectPortCandidates(onlyFreeConnectSources: true, excludeElementId: null);
            PortPickHit? portHit = ViewportPickingAndGizmoService.PickNearestPort(ray, freeSources);
            if (portHit.HasValue && Workspace.CurrentProject.Value is WorldProject project)
            {
                if (portHit.Value.PortRef.Kind == PortTargetKind.SplineOutlet)
                {
                    SplinePlacementNode? sourceSpline = Workspace.FindSpline(portHit.Value.PortRef.ElementId);
                    if (sourceSpline is not null)
                    {
                        IReadOnlyList<string> compatible = JunctionAnchorUtilities.FindCompatibleJunctionPortsForSplineOutlet(
                            project,
                            sourceSpline,
                            junctionTplKey);
                        if (0 < compatible.Count)
                        {
                            Workspace.AddChainedJunctionFromSplineOutlet(sourceSpline.Id, junctionTplKey, compatible[0]);
                            return;
                        }

                        Workspace.LastStatusMessage.Value = $"選択中の '{junctionTplKey}' には '{sourceSpline.Id}.Outlet' と互換なポートがありません。";
                        return;
                    }
                }
                else if (portHit.Value.PortRef.Kind == PortTargetKind.JunctionPort
                    && !string.IsNullOrEmpty(portHit.Value.PortRef.PortKey))
                {
                    JunctionPlacementNode? sourceJunction = Workspace.FindJunction(portHit.Value.PortRef.ElementId);
                    if (sourceJunction is not null)
                    {
                        IReadOnlyList<string> compatible = JunctionAnchorUtilities.FindCompatibleJunctionPortsForJunctionPort(
                            project,
                            sourceJunction,
                            portHit.Value.PortRef.PortKey,
                            junctionTplKey);
                        if (0 < compatible.Count)
                        {
                            Workspace.AddChainedJunctionFromJunctionPort(
                                sourceJunction.Id,
                                portHit.Value.PortRef.PortKey,
                                junctionTplKey,
                                compatible[0]);
                            return;
                        }

                        Workspace.LastStatusMessage.Value = $"選択中の '{junctionTplKey}' には '{sourceJunction.Id}.{portHit.Value.PortRef.PortKey}' と互換なポートがありません。";
                        return;
                    }
                }
            }

            WorldPoseDegreesModel placedPose = ViewportPickingAndGizmoService.SnapGroundPlacement(
                ray,
                Workspace.GridSnapMeters.Value,
                0f);
            Workspace.AddJunctionAtChunkPose(junctionTplKey, placedPose);
            return;
        }

        if (tool == EditorToolMode.ConnectPort)
        {
            HandleConnectPortClick(ray);
            return;
        }

        // Check gizmo handles first when a prop or ChunkPose spline/junction is already selected and tool is Translate or Rotate
        string? currentSelectedPropId = Workspace.SelectedPropId.Value;
        ChunkPropPlacement? selectedProp = Workspace.FindProp(currentSelectedPropId);
        if (selectedProp is not null && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
        {
            Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                ray.OriginChunk,
                selectedProp.Chunk,
                new Vector3((float)selectedProp.Pose.X, (float)selectedProp.Pose.Y, (float)selectedProp.Pose.Z));

            GizmoAxis hitAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
            if (hitAxis != GizmoAxis.None)
            {
                BeginPropGizmoDrag(selectedProp, hitAxis, ray, gizmoCenter);
                return;
            }
        }

        SplinePlacementNode? selectedSpline = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
        if (selectedSpline is not null
            && selectedSpline.Origin.Kind == SplineOriginKind.ChunkPose
            && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
        {
            Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                ray.OriginChunk,
                selectedSpline.Origin.Chunk,
                new Vector3((float)selectedSpline.Origin.Pose.X, (float)selectedSpline.Origin.Pose.Y, (float)selectedSpline.Origin.Pose.Z));

            GizmoAxis hitAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
            if (hitAxis != GizmoAxis.None)
            {
                BeginSplineGizmoDrag(selectedSpline, hitAxis, ray, gizmoCenter);
                return;
            }
        }

        JunctionPlacementNode? selectedJunction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
        if (selectedJunction is not null
            && selectedJunction.Origin.Kind == JunctionOriginKind.ChunkPose
            && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
        {
            Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                ray.OriginChunk,
                selectedJunction.Origin.Chunk,
                new Vector3((float)selectedJunction.Origin.Pose.X, (float)selectedJunction.Origin.Pose.Y, (float)selectedJunction.Origin.Pose.Z));

            GizmoAxis hitAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
            if (hitAxis != GizmoAxis.None)
            {
                BeginJunctionGizmoDrag(selectedJunction, hitAxis, ray, gizmoCenter);
                return;
            }
        }

        // Otherwise raycast-pick props, splines, and junctions in the scene
        List<PropPickCandidate> propCandidates = new();
        foreach (PropRenderEntry entry in Renderer.World.Props)
        {
            propCandidates.Add(new PropPickCandidate(
                entry.Placement.Id,
                new WorldPoseDegreesModel(entry.Placement.Chunk, entry.Placement.Pose),
                entry.LocalBounds));
        }

        List<SplinePickCandidate> splineCandidates = new();
        foreach (SplineRenderEntry entry in Renderer.World.Splines)
        {
            splineCandidates.Add(new SplinePickCandidate(
                entry.Node.Id,
                entry.PrimaryChunk,
                entry.PrimaryChunkCenterlinePoints));
        }

        List<JunctionPickCandidate> junctionCandidates = new();
        foreach (JunctionRenderEntry entry in Renderer.World.Junctions)
        {
            List<IReadOnlyList<Vector3>> combinedPolylines = new(
                entry.PrimaryChunkPathPolylines.Count + entry.PrimaryChunkCurvePolylines.Count);
            foreach (IReadOnlyList<Vector3> pl in entry.PrimaryChunkPathPolylines)
            {
                combinedPolylines.Add(pl);
            }

            foreach (IReadOnlyList<Vector3> cl in entry.PrimaryChunkCurvePolylines)
            {
                combinedPolylines.Add(cl);
            }

            WorldPoseDegreesModel jPose = new(
                new ChunkIndexModel(entry.PrimaryChunk.X, entry.PrimaryChunk.Z),
                ToPoseDegrees(entry.BuiltJunction.WorldPose.Pose));
            junctionCandidates.Add(new JunctionPickCandidate(
                entry.Node.Id,
                entry.PrimaryChunk,
                jPose,
                entry.LocalBounds,
                combinedPolylines));
        }

        PropPickHit? propHit = ViewportPickingAndGizmoService.PickNearestProp(ray, propCandidates);
        SplinePickHit? splineHit = ViewportPickingAndGizmoService.PickNearestSpline(ray, splineCandidates);
        JunctionPickHit? junctionHit = ViewportPickingAndGizmoService.PickNearestJunction(ray, junctionCandidates);

        float networkBestDist = float.MaxValue;
        string? bestSplineId = null;
        string? bestJunctionId = null;
        if (splineHit.HasValue)
        {
            networkBestDist = splineHit.Value.Distance;
            bestSplineId = splineHit.Value.SplineId;
        }

        if (junctionHit.HasValue && junctionHit.Value.Distance < networkBestDist)
        {
            networkBestDist = junctionHit.Value.Distance;
            bestSplineId = null;
            bestJunctionId = junctionHit.Value.JunctionId;
        }

        if (propHit.HasValue && (networkBestDist == float.MaxValue || propHit.Value.Distance <= networkBestDist + 0.5f))
        {
            Workspace.SelectProp(propHit.Value.PropId);
        }
        else if (bestSplineId is not null)
        {
            Workspace.SelectSpline(bestSplineId);
        }
        else if (bestJunctionId is not null)
        {
            Workspace.SelectJunction(bestJunctionId);
        }
        else
        {
            Workspace.ClearSelection();
        }
    }

    private static PoseDegreesModel ToPoseDegrees(in Pose pose)
    {
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation);
        double yawRad = double.Atan2(forward.X, forward.Z);
        double pitchRad = -double.Asin(double.Clamp(forward.Y, -1.0, 1.0));
        Quaternion baseRot = Quaternion.CreateFromYawPitchRoll((float)yawRad, (float)pitchRad, 0f);
        Vector3 baseRight = Vector3.Transform(Vector3.UnitX, baseRot);
        Vector3 baseUp = Vector3.Transform(Vector3.UnitY, baseRot);
        Vector3 actualRight = Vector3.Transform(Vector3.UnitX, pose.Orientation);
        double rollRad = double.Atan2(Vector3.Dot(actualRight, baseUp), Vector3.Dot(actualRight, baseRight));
        return new PoseDegreesModel(
            pose.Position.X,
            pose.Position.Y,
            pose.Position.Z,
            double.RadiansToDegrees(pitchRad),
            double.RadiansToDegrees(yawRad),
            double.RadiansToDegrees(rollRad));
    }

    private List<PortPickCandidate> CollectPortCandidates(bool onlyFreeConnectSources, string? excludeElementId)
    {
        List<PortPickCandidate> list = new();
        if (Renderer is null)
        {
            return list;
        }

        foreach (SplineRenderEntry entry in Renderer.World.Splines)
        {
            foreach (SplinePortWorldLocation port in entry.Ports)
            {
                if (!string.IsNullOrEmpty(excludeElementId)
                    && string.Equals(port.PortRef.ElementId, excludeElementId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (onlyFreeConnectSources)
                {
                    if (port.PortRef.Kind != PortTargetKind.SplineOutlet || port.IsConnected)
                    {
                        continue;
                    }
                }
                else if (port.IsConnected)
                {
                    continue;
                }

                list.Add(new PortPickCandidate(port.PortRef, port.Chunk, port.LocalPosition, port.IsConnected));
            }
        }

        foreach (JunctionRenderEntry entry in Renderer.World.Junctions)
        {
            foreach (SplinePortWorldLocation port in entry.Ports)
            {
                if (!string.IsNullOrEmpty(excludeElementId)
                    && string.Equals(port.PortRef.ElementId, excludeElementId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (port.IsConnected)
                {
                    continue;
                }

                list.Add(new PortPickCandidate(port.PortRef, port.Chunk, port.LocalPosition, port.IsConnected));
            }
        }

        return list;
    }

    private void HandleConnectPortClick(ViewportRay ray)
    {
        if (Workspace is null)
        {
            return;
        }

        PortReferenceModel? pendingSource = Workspace.PendingConnectSourcePort.Value;
        if (pendingSource is null)
        {
            List<PortPickCandidate> freeSources = CollectPortCandidates(onlyFreeConnectSources: true, excludeElementId: null);
            PortPickHit? sourceHit = ViewportPickingAndGizmoService.PickNearestPort(ray, freeSources);
            if (!sourceHit.HasValue)
            {
                Workspace.LastStatusMessage.Value = "接続元にする自由 Outlet またはジャンクションポートをクリックしてください。";
                return;
            }

            Workspace.PendingConnectSourcePort.Value = sourceHit.Value.PortRef;
            if (sourceHit.Value.PortRef.Kind == PortTargetKind.JunctionPort)
            {
                Workspace.SelectJunction(sourceHit.Value.PortRef.ElementId);
            }
            else
            {
                Workspace.SelectSpline(sourceHit.Value.PortRef.ElementId);
            }

            string portLabel = string.IsNullOrEmpty(sourceHit.Value.PortRef.PortKey)
                ? "Outlet"
                : sourceHit.Value.PortRef.PortKey;
            Workspace.LastStatusMessage.Value = $"接続元 '{sourceHit.Value.PortRef.ElementId}.{portLabel}' を選択しました。接続先ポートをクリックしてください (Escで解除)。";
            return;
        }

        List<PortPickCandidate> targetCandidates = CollectPortCandidates(onlyFreeConnectSources: false, excludeElementId: pendingSource.ElementId);
        PortPickHit? targetHit = ViewportPickingAndGizmoService.PickNearestPort(ray, targetCandidates);
        Workspace.PendingConnectSourcePort.Value = null;

        if (!targetHit.HasValue)
        {
            Workspace.LastStatusMessage.Value = "接続先の進路端子がヒットしなかったため、端子接続モードを解除しました。";
            return;
        }

        if (pendingSource.Kind == PortTargetKind.SplineOutlet)
        {
            Workspace.SetSplineConnectBezier(
                pendingSource.ElementId,
                new SplineConnectBezierModel(targetHit.Value.PortRef, 0.5));
        }
        else
        {
            Workspace.AddExplicitPortConnection(pendingSource, targetHit.Value.PortRef);
        }

        Workspace.ActiveToolMode.Value = EditorToolMode.Select;
    }

    private void BeginPropGizmoDrag(
        ChunkPropPlacement prop,
        GizmoAxis axis,
        ViewportRay ray,
        Vector3 gizmoCenterRelCamera)
    {
        IsDraggingGizmo = true;
        ActiveGizmoAxis = axis;
        HoveredGizmoAxis = axis;
        DraggingPropId = prop.Id;
        DraggingSplineId = null;
        DraggingJunctionId = null;
        DragStrokeId = Guid.NewGuid().ToString("N");
        DragStartPose = new WorldPoseDegreesModel(prop.Chunk, prop.Pose);
        DragGizmoOriginRelCamera = gizmoCenterRelCamera;

        if (axis == GizmoAxis.X || axis == GizmoAxis.Y || axis == GizmoAxis.Z)
        {
            Vector3 axisDir = GetAxisUnitVector(axis);
            ViewportPickingAndGizmoService.TryComputeAxisLineParameter(
                ray,
                gizmoCenterRelCamera,
                axisDir,
                out DragStartAxisParam);
        }
        else if (axis == GizmoAxis.Yaw)
        {
            ViewportPickingAndGizmoService.TryComputeYawAngleDegrees(
                ray,
                gizmoCenterRelCamera,
                out DragStartYawAngleDeg);
        }
    }

    private void BeginSplineGizmoDrag(
        SplinePlacementNode spline,
        GizmoAxis axis,
        ViewportRay ray,
        Vector3 gizmoCenterRelCamera)
    {
        IsDraggingGizmo = true;
        ActiveGizmoAxis = axis;
        HoveredGizmoAxis = axis;
        DraggingPropId = null;
        DraggingSplineId = spline.Id;
        DraggingJunctionId = null;
        DragStrokeId = Guid.NewGuid().ToString("N");
        DragStartPose = new WorldPoseDegreesModel(spline.Origin.Chunk, spline.Origin.Pose);
        DragGizmoOriginRelCamera = gizmoCenterRelCamera;

        if (axis == GizmoAxis.X || axis == GizmoAxis.Y || axis == GizmoAxis.Z)
        {
            Vector3 axisDir = GetAxisUnitVector(axis);
            ViewportPickingAndGizmoService.TryComputeAxisLineParameter(
                ray,
                gizmoCenterRelCamera,
                axisDir,
                out DragStartAxisParam);
        }
        else if (axis == GizmoAxis.Yaw)
        {
            ViewportPickingAndGizmoService.TryComputeYawAngleDegrees(
                ray,
                gizmoCenterRelCamera,
                out DragStartYawAngleDeg);
        }
    }

    private void BeginJunctionGizmoDrag(
        JunctionPlacementNode junction,
        GizmoAxis axis,
        ViewportRay ray,
        Vector3 gizmoCenterRelCamera)
    {
        IsDraggingGizmo = true;
        ActiveGizmoAxis = axis;
        HoveredGizmoAxis = axis;
        DraggingPropId = null;
        DraggingSplineId = null;
        DraggingJunctionId = junction.Id;
        DragStrokeId = Guid.NewGuid().ToString("N");
        DragStartPose = new WorldPoseDegreesModel(junction.Origin.Chunk, junction.Origin.Pose);
        DragGizmoOriginRelCamera = gizmoCenterRelCamera;

        if (axis == GizmoAxis.X || axis == GizmoAxis.Y || axis == GizmoAxis.Z)
        {
            Vector3 axisDir = GetAxisUnitVector(axis);
            ViewportPickingAndGizmoService.TryComputeAxisLineParameter(
                ray,
                gizmoCenterRelCamera,
                axisDir,
                out DragStartAxisParam);
        }
        else if (axis == GizmoAxis.Yaw)
        {
            ViewportPickingAndGizmoService.TryComputeYawAngleDegrees(
                ray,
                gizmoCenterRelCamera,
                out DragStartYawAngleDeg);
        }
    }

    private void OnMouseMove(int pixelX, int pixelY, int deltaX, int deltaY)
    {
        if (Renderer is null)
        {
            return;
        }

        SizeI clientSize = new(Renderer.PixelWidth, Renderer.PixelHeight);
        if (IsRightDown)
        {
            ActiveSplineCursorProbe = null;
            Renderer.CameraController.RotateRightDrag(new Vector2(deltaX, deltaY), clientSize);
            return;
        }

        if (IsMiddleDown)
        {
            ActiveSplineCursorProbe = null;
            Renderer.CameraController.PanMiddleDrag(new Vector2(deltaX, deltaY), clientSize);
            return;
        }

        if (Renderer.ActiveMode == EditorRenderMode.ScriptVerification)
        {
            ActiveSplineCursorProbe = null;
            return;
        }

        if (Workspace is null)
        {
            return;
        }

        ViewContext viewCtx = Renderer.CreateViewContext();
        ViewportRay ray = ViewportPickingAndGizmoService.CreateRay(
            pixelX,
            pixelY,
            Renderer.PixelWidth,
            Renderer.PixelHeight,
            viewCtx);

        if (IsLeftDown && IsDraggingGizmo && (DraggingPropId is not null || DraggingSplineId is not null || DraggingJunctionId is not null))
        {
            ActiveSplineCursorProbe = null;
            UpdateActiveGizmoDrag(ray);
            return;
        }

        EditorToolMode tool = Workspace.ActiveToolMode.Value;
        if (tool == EditorToolMode.PlaceProp || tool == EditorToolMode.PlaceSpline || tool == EditorToolMode.PlaceJunction)
        {
            ActiveSplineCursorProbe = null;
            WorldPoseDegreesModel groundPose = ViewportPickingAndGizmoService.SnapGroundPlacement(
                ray,
                Workspace.GridSnapMeters.Value,
                0f);
            PlacementCursorRelCamera = WorldCoordinateHelper.ToChunkRelativePosition(
                ray.OriginChunk,
                groundPose.Chunk,
                new Vector3((float)groundPose.LocalPose.X, (float)groundPose.LocalPose.Y, (float)groundPose.LocalPose.Z));
            HoveredGizmoAxis = GizmoAxis.None;
            return;
        }

        PlacementCursorRelCamera = null;

        string? selectedSplineIdForProbe = Workspace.SelectedSplineId.Value;
        if (!string.IsNullOrEmpty(selectedSplineIdForProbe)
            && Renderer.World.TryGetSplineEntry(selectedSplineIdForProbe, out SplineRenderEntry? hoveredSplineEntry)
            && hoveredSplineEntry is not null)
        {
            ActiveSplineCursorProbe = ViewportPickingAndGizmoService.TryProjectRayToSpline(ray, hoveredSplineEntry);
        }
        else
        {
            ActiveSplineCursorProbe = null;
        }

        ChunkPropPlacement? selectedProp = Workspace.FindProp(Workspace.SelectedPropId.Value);
        if (selectedProp is not null && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
        {
            Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                ray.OriginChunk,
                selectedProp.Chunk,
                new Vector3((float)selectedProp.Pose.X, (float)selectedProp.Pose.Y, (float)selectedProp.Pose.Z));
            HoveredGizmoAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
        }
        else
        {
            SplinePlacementNode? selectedSpline = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
            if (selectedSpline is not null
                && selectedSpline.Origin.Kind == SplineOriginKind.ChunkPose
                && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
            {
                Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                    ray.OriginChunk,
                    selectedSpline.Origin.Chunk,
                    new Vector3((float)selectedSpline.Origin.Pose.X, (float)selectedSpline.Origin.Pose.Y, (float)selectedSpline.Origin.Pose.Z));
                HoveredGizmoAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
            }
            else
            {
                JunctionPlacementNode? selectedJunction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
                if (selectedJunction is not null
                    && selectedJunction.Origin.Kind == JunctionOriginKind.ChunkPose
                    && (tool == EditorToolMode.Translate || tool == EditorToolMode.Rotate))
                {
                    Vector3 gizmoCenter = WorldCoordinateHelper.ToChunkRelativePosition(
                        ray.OriginChunk,
                        selectedJunction.Origin.Chunk,
                        new Vector3((float)selectedJunction.Origin.Pose.X, (float)selectedJunction.Origin.Pose.Y, (float)selectedJunction.Origin.Pose.Z));
                    HoveredGizmoAxis = ViewportPickingAndGizmoService.HitTestGizmo(ray, gizmoCenter, tool);
                }
                else
                {
                    HoveredGizmoAxis = GizmoAxis.None;
                }
            }
        }
    }

    private void UpdateActiveGizmoDrag(ViewportRay ray)
    {
        if (Renderer is null || Workspace is null || (DraggingPropId is null && DraggingSplineId is null && DraggingJunctionId is null))
        {
            return;
        }

        WorldPoseDegreesModel updatedPose = DragStartPose;

        if (ActiveGizmoAxis == GizmoAxis.X || ActiveGizmoAxis == GizmoAxis.Y || ActiveGizmoAxis == GizmoAxis.Z)
        {
            Vector3 axisDir = GetAxisUnitVector(ActiveGizmoAxis);
            if (!ViewportPickingAndGizmoService.TryComputeAxisLineParameter(
                    ray,
                    DragGizmoOriginRelCamera,
                    axisDir,
                    out float currentParam))
            {
                return;
            }

            float deltaMeters = currentParam - DragStartAxisParam;
            updatedPose = ViewportPickingAndGizmoService.ApplyAxisTranslation(
                DragStartPose,
                ActiveGizmoAxis,
                deltaMeters,
                Workspace.GridSnapMeters.Value);
        }
        else if (ActiveGizmoAxis == GizmoAxis.Yaw)
        {
            if (!ViewportPickingAndGizmoService.TryComputeYawAngleDegrees(
                    ray,
                    DragGizmoOriginRelCamera,
                    out float currentAngleDeg))
            {
                return;
            }

            float deltaDeg = currentAngleDeg - DragStartYawAngleDeg;
            updatedPose = ViewportPickingAndGizmoService.ApplyYawRotation(
                DragStartPose,
                deltaDeg,
                Workspace.AngleSnapDegrees.Value);
        }

        if (DraggingPropId is not null)
        {
            string mergeKey = $"GizmoDrag.{DraggingPropId}.{DragStrokeId}";
            SuppressNextRevisionSync = true;
            try
            {
                if (Workspace.SetPropPose(DraggingPropId, updatedPose, mergeKey))
                {
                    ChunkPropPlacement? updatedProp = Workspace.FindProp(DraggingPropId);
                    if (updatedProp is not null)
                    {
                        Renderer.World.UpdatePropPose(updatedProp);
                    }
                }
            }
            finally
            {
                SuppressNextRevisionSync = false;
            }
        }
        else if (DraggingSplineId is not null)
        {
            string mergeKey = $"GizmoDrag.Spline.{DraggingSplineId}.{DragStrokeId}";
            Workspace.SetSplineOriginPose(DraggingSplineId, updatedPose.Chunk, updatedPose.LocalPose, mergeKey);
        }
        else if (DraggingJunctionId is not null)
        {
            string mergeKey = $"GizmoDrag.Junction.{DraggingJunctionId}.{DragStrokeId}";
            Workspace.MoveJunctionChunkPose(DraggingJunctionId, updatedPose, mergeKey);
        }
    }

    private static Vector3 GetAxisUnitVector(GizmoAxis axis)
    {
        return axis switch
        {
            GizmoAxis.X => Vector3.UnitX,
            GizmoAxis.Y => Vector3.UnitY,
            GizmoAxis.Z => Vector3.UnitZ,
            _ => Vector3.UnitX,
        };
    }
}
