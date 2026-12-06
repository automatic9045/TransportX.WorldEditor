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

public static partial class EditorSplineNetworkBuilder
{
    private static void BuildSingleJunction(
        WorldProject project,
        EditorWorld world,
        JunctionPlacementNode node,
        IGraphicsHost graphicsHost,
        IPhysicsHost physicsHost,
        IModelCollection models,
        IErrorCollector errorCollector,
        IReadOnlyDictionary<string, LaneLayout> runtimeLayouts,
        IReadOnlyDictionary<string, CrossSection> runtimeCrossSections,
        IReadOnlyDictionary<string, LaneTrafficGroup> trafficGroups,
        IReadOnlyDictionary<LaneTrafficGroup, Vector4> groupColors,
        HashSet<IModel> sharedBundleModels,
        IReadOnlyDictionary<string, List<SplineBase>> builtSplinesById,
        Dictionary<string, Junction> builtJunctionsById,
        BuiltSplineNetworkResult result)
    {
        if (!project.JunctionTemplates.TryGetValue(node.TemplateKey, out JunctionTemplateDocument? templateDoc))
        {
            errorCollector.Report(new Error(
                ErrorLevel.Error,
                $"ジャンクション '{node.Id}' のテンプレート '{node.TemplateKey}' が見つかりません。",
                node.Id));
            return;
        }

        Dictionary<string, PortDefinition> portDefMap = new(StringComparer.Ordinal);
        List<PortDefinition> portDefs = new();
        foreach (JunctionPortDefinition port in templateDoc.Ports)
        {
            if (string.IsNullOrWhiteSpace(port.Key) || portDefMap.ContainsKey(port.Key))
            {
                continue;
            }

            LaneLayout portLayout = !string.IsNullOrEmpty(port.LayoutKey)
                && runtimeLayouts.TryGetValue(port.LayoutKey, out LaneLayout? resolved)
                ? resolved
                : new LaneLayout();
            PortDefinition def = new(port.Key, portLayout, ToLocalPose(port.Pose));
            portDefMap[port.Key] = def;
            portDefs.Add(def);
        }

        foreach (JunctionRelayDefinition relay in templateDoc.Relays)
        {
            LaneLayout relayLayout = !string.IsNullOrEmpty(relay.LayoutKey)
                && runtimeLayouts.TryGetValue(relay.LayoutKey, out LaneLayout? resolved)
                ? resolved
                : new LaneLayout();
            Pose relayPose = ToLocalPose(relay.Pose);
            if (!string.IsNullOrWhiteSpace(relay.InputKey) && !portDefMap.ContainsKey(relay.InputKey))
            {
                PortDefinition inDef = new(relay.InputKey, relayLayout, relayPose);
                portDefMap[relay.InputKey] = inDef;
                portDefs.Add(inDef);
            }

            if (!string.IsNullOrWhiteSpace(relay.OutputKey) && !portDefMap.ContainsKey(relay.OutputKey))
            {
                PortDefinition outDef = new(relay.OutputKey, relayLayout.Opposition, Pose.CreateRotationY(float.Pi) * relayPose);
                portDefMap[relay.OutputKey] = outDef;
                portDefs.Add(outDef);
            }
        }

        Junction junction;
        if (node.Origin.Kind == JunctionOriginKind.FromSplineOutlet
            && !string.IsNullOrEmpty(node.Origin.SourceNodeId)
            && builtSplinesById.TryGetValue(node.Origin.SourceNodeId, out List<SplineBase>? prevSplines)
            && 0 < prevSplines.Count)
        {
            SplineBase prevTail = prevSplines[^1];
            string targetPortKey = node.Origin.TargetPortKey ?? string.Empty;
            if (prevTail is Spline concreteSpline
                && portDefMap.TryGetValue(targetPortKey, out PortDefinition? targetPortDef)
                && !concreteSpline.Outlet.IsConnected
                && concreteSpline.Outlet.Layout.CanConnectTo(targetPortDef.Layout))
            {
                junction = concreteSpline.ConnectNew(targetPortDef, wp => new Junction(wp, portDefs));
            }
            else
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"ジャンクション '{node.Id}' とスプライン '{node.Origin.SourceNodeId}' のポート '{targetPortKey}' を接続できないため非接続で構築します。",
                    node.Id));
                WorldPose fallbackPose = prevTail.Outlet.Offset * prevTail.WorldPose;
                junction = new Junction(fallbackPose, portDefs);
            }
        }
        else if (node.Origin.Kind == JunctionOriginKind.FromJunctionPort
            && !string.IsNullOrEmpty(node.Origin.SourceNodeId)
            && builtJunctionsById.TryGetValue(node.Origin.SourceNodeId, out Junction? prevJunction)
            && !string.IsNullOrEmpty(node.Origin.SourcePortKey)
            && prevJunction.Ports.TryGetValue(node.Origin.SourcePortKey, out NetworkPort? srcPort))
        {
            string targetPortKey = node.Origin.TargetPortKey ?? string.Empty;
            if (portDefMap.TryGetValue(targetPortKey, out PortDefinition? targetPortDef)
                && !srcPort.IsConnected
                && srcPort.Layout.CanConnectTo(targetPortDef.Layout))
            {
                junction = prevJunction.ConnectNew(srcPort, targetPortDef, wp => new Junction(wp, portDefs));
            }
            else
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"ジャンクション '{node.Id}' と '{node.Origin.SourceNodeId}.{node.Origin.SourcePortKey}' のポートを接続できないため非接続で構築します。",
                    node.Id));
                WorldPose fallbackPose = srcPort.Offset * prevJunction.WorldPose;
                junction = new Junction(fallbackPose, portDefs);
            }
        }
        else
        {
            WorldPose worldPose = WorldCoordinateHelper.ToWorldPose(node.Origin.Chunk, node.Origin.Pose);
            junction = new Junction(worldPose, portDefs);
        }

        junction.DebugName = node.Key ?? node.Id;
        builtJunctionsById[node.Id] = junction;

        foreach (JunctionRelayDefinition relay in templateDoc.Relays)
        {
            if (junction.Ports.TryGetValue(relay.InputKey, out NetworkPort? inPort)
                && junction.Ports.TryGetValue(relay.OutputKey, out NetworkPort? outPort)
                && !inPort.IsConnected
                && !outPort.IsConnected)
            {
                inPort.ConnectTo(outPort);
            }
        }

        Dictionary<string, JunctionPathOverrideModel> pathOverrides = new(StringComparer.Ordinal);
        foreach (JunctionPathOverrideModel pov in node.PathOverrides)
        {
            pathOverrides[pov.PathKey] = pov;
        }

        Dictionary<string, JunctionCurveOverrideModel> curveOverrides = new(StringComparer.Ordinal);
        foreach (JunctionCurveOverrideModel cov in node.CurveOverrides)
        {
            curveOverrides[cov.CurveKey] = cov;
        }

        List<TransformedModelTemplate> allPropTemplates = new();
        foreach (JunctionStaticPropPlacement staticProp in templateDoc.Props)
        {
            AppendStaticPropTemplate(staticProp, models, physicsHost, allPropTemplates);
        }

        foreach (JunctionStaticPropPlacement staticProp in node.Props)
        {
            AppendStaticPropTemplate(staticProp, models, physicsHost, allPropTemplates);
        }

        List<(IPoseCurve Curve, List<SplineExtrusion> Extrusions)> pendingExtrusions = new();
        List<IReadOnlyList<Vector3>> primaryPathPolylines = new();
        List<IReadOnlyList<Vector3>> primaryCurvePolylines = new();
        Chunk primaryChunkObj = world.Chunks.GetOrAddFor(junction);
        ChunkIndex primaryChunk = primaryChunkObj.Index;

        foreach (JunctionPathTemplateModel pathModel in templateDoc.Paths)
        {
            if (!portDefMap.TryGetValue(pathModel.FromPortKey, out PortDefinition? fromDef)
                || !portDefMap.TryGetValue(pathModel.ToPortKey, out PortDefinition? toDef)
                || !junction.Ports.TryGetValue(pathModel.FromPortKey, out NetworkPort? fromPort)
                || !junction.Ports.TryGetValue(pathModel.ToPortKey, out NetworkPort? toPort))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{node.Id}' パス '{pathModel.Key}' の接続ポートが見つかりません。", node.Id));
                continue;
            }

            if (pathModel.FromPinIndex < 0
                || fromPort.Pins.Count <= pathModel.FromPinIndex
                || pathModel.ToPinIndex < 0
                || toPort.Pins.Count <= pathModel.ToPinIndex)
            {
                errorCollector.Report(new Error(ErrorLevel.Error, $"ジャンクション '{node.Id}' パス '{pathModel.Key}' のピン番号が範囲外です。", node.Id));
                continue;
            }

            LanePin fromPin = fromPort.Pins[pathModel.FromPinIndex];
            LanePin toPin = toPort.Pins[pathModel.ToPinIndex];
            if (!fromPin.Definition.Directions.IsOppositeOf(toPin.Definition.Directions))
            {
                errorCollector.Report(new Error(ErrorLevel.Error, $"ジャンクション '{node.Id}' パス '{pathModel.Key}' の始点/終点ピンの進行方向が一致しません。", node.Id));
                continue;
            }

            Pose startPose = Pose.CreateRotationY(float.Pi) * fromDef.GetPinLocalPose(pathModel.FromPinIndex);
            Pose endPose = toDef.GetPinLocalPose(pathModel.ToPinIndex);

            Dictionary<string, double> pathAnchors = new(StringComparer.Ordinal);
            List<IPoseCurve> pathCurves = BuildSegmentPoseCurves(
                startPose,
                endPose,
                pathModel.Segments,
                finalizeWithBezierToEnd: true,
                pathAnchors);

            if (pathCurves.Count == 0)
            {
                continue;
            }

            CompositePoseCurve pathCompositeCurve = new(pathCurves);
            List<CompositeLanePath.WidthPoint> widthPoints = BuildPathWidthPoints(pathModel.WidthSegments, pathAnchors, errorCollector, node.Id);

            LaneTrafficGroup allowedTraffic = fromPin.Definition.AllowedTraffic;
            if (!string.IsNullOrWhiteSpace(pathModel.AllowedTrafficGroupKey))
            {
                if (trafficGroups.TryGetValue(pathModel.AllowedTrafficGroupKey, out LaneTrafficGroup? group))
                {
                    if (!group.Types.All(fromPin.Definition.AllowedTraffic.Contains))
                    {
                        errorCollector.Report(new Error(
                            ErrorLevel.Error,
                            $"ジャンクション '{node.Id}' パス '{pathModel.Key}' の進路種別 '{pathModel.AllowedTrafficGroupKey}' に始点ピンで許可されていない種別が含まれています。",
                            node.Id));
                    }

                    allowedTraffic = group & fromPin.Definition.AllowedTraffic;
                }
                else
                {
                    errorCollector.Report(new Error(
                        ErrorLevel.Warning,
                        $"ジャンクション '{node.Id}' パス '{pathModel.Key}' の進路種別グループ '{pathModel.AllowedTrafficGroupKey}' が見つかりません。",
                        node.Id));
                    allowedTraffic = new LaneTrafficGroup();
                }
            }

            try
            {
                CompositeLanePath lanePath = new(pathModel.Key, fromPin, toPin, allowedTraffic, pathCurves, widthPoints);
                lanePath.DebugColor = groupColors.TryGetValue(lanePath.AllowedTraffic, out Vector4 col) ? col : Vector4.One;
                junction.Wire(lanePath);
            }
            catch (Exception ex)
            {
                errorCollector.Report(new Error(ErrorLevel.Error, $"ジャンクション '{node.Id}' パス '{pathModel.Key}' の接続に失敗しました: {ex.Message}", node.Id));
                continue;
            }

            primaryPathPolylines.Add(SamplePoseCurvePoints(pathCompositeCurve, junction.WorldPose, primaryChunk));

            List<SplineProp> pathProps = new();
            List<SplineExtrusion> pathExtrusions = new();
            CollectCurveRules(pathModel.Props, pathModel.Extrusions, pathAnchors, runtimeCrossSections, models, physicsHost, errorCollector, node.Id, pathProps, pathExtrusions);
            if (pathOverrides.TryGetValue(pathModel.Key, out JunctionPathOverrideModel? pov))
            {
                CollectCurveRules(pov.Props, pov.Extrusions, pathAnchors, runtimeCrossSections, models, physicsHost, errorCollector, node.Id, pathProps, pathExtrusions);
            }

            foreach (SplineProp prop in pathProps)
            {
                allPropTemplates.AddRange(prop.Build(physicsHost, pathCompositeCurve));
            }

            if (0 < pathExtrusions.Count)
            {
                pendingExtrusions.Add((pathCompositeCurve, pathExtrusions));
            }
        }

        foreach (JunctionCurveTemplateModel curveModel in templateDoc.Curves)
        {
            if (!TryResolveCurveStartPose(curveModel.Origin, portDefMap, out Pose curveStartPose))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{node.Id}' 補助曲線 '{curveModel.Key}' の起点ポートが未定義です。", node.Id));
                continue;
            }

            Dictionary<string, double> curveAnchors = new(StringComparer.Ordinal);
            List<IPoseCurve> auxCurves = BuildSegmentPoseCurves(
                curveStartPose,
                null,
                curveModel.Segments,
                finalizeWithBezierToEnd: false,
                curveAnchors);

            IPoseCurve compositeCurve = auxCurves.Count == 0 ? IPoseCurve.Empty : new CompositePoseCurve(auxCurves);
            if (0 < auxCurves.Count)
            {
                primaryCurvePolylines.Add(SamplePoseCurvePoints(compositeCurve, junction.WorldPose, primaryChunk));
            }

            List<SplineProp> curveProps = new();
            List<SplineExtrusion> curveExtrusions = new();
            CollectCurveRules(curveModel.Props, curveModel.Extrusions, curveAnchors, runtimeCrossSections, models, physicsHost, errorCollector, node.Id, curveProps, curveExtrusions);
            if (curveOverrides.TryGetValue(curveModel.Key, out JunctionCurveOverrideModel? cov))
            {
                CollectCurveRules(cov.Props, cov.Extrusions, curveAnchors, runtimeCrossSections, models, physicsHost, errorCollector, node.Id, curveProps, curveExtrusions);
            }

            foreach (SplineProp prop in curveProps)
            {
                allPropTemplates.AddRange(prop.Build(physicsHost, compositeCurve));
            }

            if (0 < curveExtrusions.Count && 1e-4f < compositeCurve.Length)
            {
                pendingExtrusions.Add((compositeCurve, curveExtrusions));
            }
        }

        try
        {
            if (0 < allPropTemplates.Count)
            {
                junction.AddProps(graphicsHost.Device, physicsHost, allPropTemplates);
            }

            foreach ((IPoseCurve extCurve, List<SplineExtrusion> extrusions) in pendingExtrusions)
            {
                junction.PutExtrusions(graphicsHost.Device, physicsHost, extCurve, extrusions);
            }
        }
        catch (Exception ex)
        {
            errorCollector.Report(new Error(ErrorLevel.Error, $"ジャンクション '{node.Id}' の 3D メッシュ構築に失敗しました: {ex.Message}", node.Id));
        }

        primaryChunkObj.Network.Add(junction);
        result.TrackNetworkElement(junction);

        HashSet<IModel> seenProceduralModels = new(ReferenceEqualityComparer.Instance);
        Vector3 boundsMin = new(float.MaxValue);
        Vector3 boundsMax = new(float.MinValue);
        bool hasAnyPoint = false;

        foreach (TransformedModel tm in junction.Models)
        {
            if (tm is CollidableTransformedModel collidable)
            {
                collidable.SetFromCamera(primaryChunk - world.Camera.WorldPose.Chunk);
            }

            if (tm is not MergedStaticTransformedModel
                && !sharedBundleModels.Contains(tm.Resource.Model)
                && seenProceduralModels.Add(tm.Resource.Model))
            {
                result.TrackProceduralResource(tm.Resource);
            }
        }

        foreach (IReadOnlyList<Vector3> poly in primaryPathPolylines)
        {
            AccumulateRelativeBounds(poly, junction.WorldPose.Pose, ref boundsMin, ref boundsMax, ref hasAnyPoint);
        }

        foreach (IReadOnlyList<Vector3> poly in primaryCurvePolylines)
        {
            AccumulateRelativeBounds(poly, junction.WorldPose.Pose, ref boundsMin, ref boundsMax, ref hasAnyPoint);
        }

        BoundingBox localBounds = hasAnyPoint
            ? new BoundingBox(boundsMin - new Vector3(1f, 0.25f, 1f), boundsMax + new Vector3(1f, 1.5f, 1f))
            : new BoundingBox(new Vector3(-3f, 0f, -3f), new Vector3(3f, 2f, 3f));

        List<SplinePortWorldLocation> ports = BuildJunctionPortLocations(node.Id, templateDoc, junction);

        result.JunctionEntries[node.Id] = new JunctionRenderEntry(
            node,
            junction,
            primaryChunk,
            junction.WorldPose.Pose.Position,
            localBounds,
            ports,
            primaryPathPolylines,
            primaryCurvePolylines);
    }

    private static void ConnectExplicitPorts(
        WorldProject project,
        IReadOnlyDictionary<string, List<SplineBase>> builtSplinesById,
        IReadOnlyDictionary<string, Junction> builtJunctionsById,
        IErrorCollector errorCollector)
    {
        foreach (ExplicitPortConnection conn in project.Placement.Connections)
        {
            NetworkPort? fromPort = ResolveRuntimePort(conn.From, builtSplinesById, builtJunctionsById);
            NetworkPort? toPort = ResolveRuntimePort(conn.To, builtSplinesById, builtJunctionsById);
            if (fromPort is null || toPort is null)
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"Network.Connect({conn.From.ElementId}, {conn.To.ElementId}) の対象ポートが見つかりません。",
                    conn.From.ElementId));
                continue;
            }

            if (fromPort.IsConnected || toPort.IsConnected)
            {
                continue;
            }

            if (!fromPort.Layout.CanConnectTo(toPort.Layout))
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Error,
                    $"Network.Connect({conn.From.ElementId}, {conn.To.ElementId}) の LaneLayout が互換ではありません。",
                    conn.From.ElementId));
                continue;
            }

            fromPort.ConnectTo(toPort);
        }
    }

    private static void RefreshPortConnectionStates(BuiltSplineNetworkResult result)
    {
        foreach (SplineRenderEntry entry in result.Entries.Values)
        {
            if (entry.BuiltSegments.Count == 0)
            {
                continue;
            }

            SplineBase head = entry.BuiltSegments[0];
            SplineBase tail = entry.BuiltSegments[^1];
            entry.Ports = new SplinePortWorldLocation[]
            {
                BuildPortLocation(new PortReferenceModel(entry.Node.Id, PortTargetKind.SplineInlet), head, head.Inlet),
                BuildPortLocation(new PortReferenceModel(entry.Node.Id, PortTargetKind.SplineOutlet), tail, tail.Outlet),
            };
        }

        foreach (JunctionRenderEntry entry in result.JunctionEntries.Values)
        {
            List<SplinePortWorldLocation> updated = new(entry.Ports.Count);
            foreach (SplinePortWorldLocation port in entry.Ports)
            {
                bool connected = !string.IsNullOrEmpty(port.PortRef.PortKey)
                    && entry.BuiltJunction.Ports.TryGetValue(port.PortRef.PortKey, out NetworkPort? runtimePort)
                    && runtimePort.IsConnected;
                updated.Add(port with { IsConnected = connected });
            }

            entry.Ports = updated;
        }
    }

    private static Pose ToLocalPose(PoseDegreesModel pose)
    {
        return SixDoF.FromDegrees(
            (float)pose.X,
            (float)pose.Y,
            (float)pose.Z,
            (float)pose.RotationX,
            (float)pose.RotationY,
            (float)pose.RotationZ).ToPose();
    }

    private static bool LayoutsEquivalent(LaneLayout a, LaneLayout b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a.Lanes.Count != b.Lanes.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Lanes.Count; i++)
        {
            Lane la = a.Lanes[i];
            Lane lb = b.Lanes[i];
            if (la.Directions != lb.Directions
                || 1e-4f < float.Abs(la.Position.X - lb.Position.X)
                || 1e-4f < float.Abs(la.Position.Y - lb.Position.Y)
                || 1e-4f < float.Abs(la.Width.Left - lb.Width.Left)
                || 1e-4f < float.Abs(la.Width.Right - lb.Width.Right))
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendStaticPropTemplate(
        JunctionStaticPropPlacement prop,
        IModelCollection models,
        IPhysicsHost physicsHost,
        List<TransformedModelTemplate> destination)
    {
        ModelResourceSet modelRes = models.TryGetModel(prop.ModelKey, out ModelResourceSet found)
            ? found
            : ModelResourceSet.Empty();
        destination.Add(StaticTransformedModelTemplate.CreateStaticOrNonCollision(physicsHost, modelRes, ToLocalPose(prop.Pose)));
    }

    private static bool TryResolveCurveStartPose(
        JunctionCurveOriginModel origin,
        IReadOnlyDictionary<string, PortDefinition> portDefs,
        out Pose startPose)
    {
        if (origin.Kind == JunctionCurveOriginKind.PortPinRelative)
        {
            if (string.IsNullOrEmpty(origin.PortKey)
                || !portDefs.TryGetValue(origin.PortKey, out PortDefinition? port)
                || origin.PinIndex < 0
                || port.Layout.Lanes.Count <= origin.PinIndex)
            {
                startPose = Pose.Identity;
                return false;
            }

            Pose offset = origin.HasPortPinOffset ? ToLocalPose(origin.Pose) : Pose.Identity;
            startPose = offset * Pose.CreateRotationY(float.Pi) * port.GetPinLocalPose(origin.PinIndex);
            return true;
        }

        startPose = ToLocalPose(origin.Pose);
        return true;
    }

    private static List<IPoseCurve> BuildSegmentPoseCurves(
        Pose startPose,
        Pose? endPose,
        IReadOnlyList<JunctionCurveSegment> segments,
        bool finalizeWithBezierToEnd,
        Dictionary<string, double> anchors)
    {
        List<IPoseCurve> curves = new();
        Pose current = startPose;
        double s = 0.0;
        bool finalized = false;

        foreach (JunctionCurveSegment seg in segments)
        {
            bool isToEnd = seg.Kind == JunctionCurveSegmentKind.StraightToEnd
                || seg.Kind == JunctionCurveSegmentKind.BezierToEnd;
            Pose target = isToEnd && endPose.HasValue ? endPose.Value : ToLocalPose(seg.TargetPose);
            bool isBezier = seg.Kind == JunctionCurveSegmentKind.BezierTo
                || seg.Kind == JunctionCurveSegmentKind.BezierToEnd;

            float dist = Vector3.Distance(current.Position, target.Position);
            if (isBezier)
            {
                if (1e-4f < dist)
                {
                    BezierPoseCurve bezier = new(current, target, (float)seg.HandleScale);
                    curves.Add(bezier);
                    s += bezier.Length;
                }
            }
            else if (1e-4f < dist)
            {
                LinearPoseCurve linear = new(current, target);
                curves.Add(linear);
                s += linear.Length;
            }

            current = target;
            if (!string.IsNullOrEmpty(seg.OutputAnchorId))
            {
                anchors[seg.OutputAnchorId] = s;
            }

            if (isToEnd)
            {
                finalized = true;
                break;
            }
        }

        if (finalizeWithBezierToEnd && !finalized && endPose.HasValue)
        {
            float dist = Vector3.Distance(current.Position, endPose.Value.Position);
            if (1e-4f < dist)
            {
                curves.Add(new BezierPoseCurve(current, endPose.Value, 0.5f));
            }
        }

        return curves;
    }

    private static List<CompositeLanePath.WidthPoint> BuildPathWidthPoints(
        IReadOnlyList<JunctionWidthSegment> widthSegments,
        Dictionary<string, double> anchors,
        IErrorCollector errorCollector,
        string elementId)
    {
        List<CompositeLanePath.WidthPoint> points = new();
        double s = 0.0;
        LaneWidth lastWidth = new(2f, 2f);

        foreach (JunctionWidthSegment seg in widthSegments)
        {
            if (!seg.Length.TryResolve(anchors, out double stepLen))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{elementId}' の Width アンカー '{seg.Length.AnchorId}' が未定義です。", elementId));
                stepLen = seg.Length.Offset;
            }

            s += double.Max(0.0, stepLen);
            LaneWidth nextWidth = seg.Kind == JunctionWidthSegmentKind.Constant
                ? lastWidth
                : new LaneWidth((float)seg.LeftWidth, (float)seg.RightWidth);
            lastWidth = nextWidth;
            points.Add(new CompositeLanePath.WidthPoint((float)s, nextWidth));

            if (!string.IsNullOrEmpty(seg.OutputAnchorId))
            {
                anchors[seg.OutputAnchorId] = s;
            }
        }

        return points;
    }

    private static void CollectCurveRules(
        IReadOnlyList<CurvePropPlacementRule> propRules,
        IReadOnlyList<CurveExtrusionPlacementRule> extrusionRules,
        IReadOnlyDictionary<string, double> anchors,
        IReadOnlyDictionary<string, CrossSection> runtimeCrossSections,
        IModelCollection models,
        IPhysicsHost physicsHost,
        IErrorCollector errorCollector,
        string nodeId,
        List<SplineProp> propsOut,
        List<SplineExtrusion> extrusionsOut)
    {
        foreach (CurvePropPlacementRule propRule in propRules)
        {
            if (propRule.ModelKeys.Count == 0)
            {
                continue;
            }

            if (!propRule.From.TryResolve(anchors, out double resolvedFrom))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{nodeId}' の PutProp.From アンカー '{propRule.From.AnchorId}' が未定義です。", nodeId));
                continue;
            }

            Pose pose = ToLocalPose(propRule.Pose);
            TransformedModelTemplate[] templates = new TransformedModelTemplate[propRule.ModelKeys.Count];
            for (int i = 0; i < templates.Length; i++)
            {
                string mk = propRule.ModelKeys[i];
                ModelResourceSet modelRes = models.TryGetModel(mk, out ModelResourceSet found) ? found : ModelResourceSet.Empty();
                templates[i] = StaticTransformedModelTemplate.CreateStaticOrNonCollision(physicsHost, modelRes, pose);
            }

            int previewCount = propRule.Count <= MaxPreviewPropInstancesPerRule ? propRule.Count : MaxPreviewPropInstancesPerRule;
            if (propRule.Count != int.MaxValue && MaxPreviewPropInstancesPerRule < propRule.Count)
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"'{nodeId}' のプロップ配置 [{string.Join(",", propRule.ModelKeys)}] はプレビュー上限 {MaxPreviewPropInstancesPerRule} 個までに制限して表示します。",
                    nodeId));
            }

            propsOut.Add(new SplineProp(templates, (float)resolvedFrom, (float)propRule.Span, (float)propRule.Interval, previewCount));
        }

        foreach (CurveExtrusionPlacementRule extRule in extrusionRules)
        {
            if (!extRule.From.TryResolve(anchors, out double resolvedFrom))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{nodeId}' の PutExtrusion.From アンカー '{extRule.From.AnchorId}' が未定義です。", nodeId));
                continue;
            }

            double resolvedTo = float.MaxValue;
            if (extRule.To.HasValue)
            {
                if (!extRule.To.Value.TryResolve(anchors, out double toVal))
                {
                    errorCollector.Report(new Error(ErrorLevel.Warning, $"ジャンクション '{nodeId}' の PutExtrusion.To アンカー '{extRule.To.Value.AnchorId}' が未定義です。", nodeId));
                    continue;
                }

                resolvedTo = toVal;
            }

            if (!runtimeCrossSections.TryGetValue(extRule.CrossSectionKey, out CrossSection? cs))
            {
                cs = CrossSection.Empty;
            }

            float clampedInterval = float.Max(0.25f, (float)extRule.BaseInterval);
            float clampedDeviation = float.Max(0.001f, (float)extRule.MaxDeviation);
            float angleRad = (float)(float.Max(0.1f, (float)extRule.MaxAngleDeltaDeg) * (float.Pi / 180f));
            float clampedTo = (float)double.Min(resolvedTo, float.MaxValue);
            AdaptiveCurveSampler sampler = new(clampedInterval, clampedDeviation, angleRad, (float)resolvedFrom, clampedTo);
            SplineExtrusion extrusion = new(cs, sampler, new Vector2((float)extRule.OffsetX, (float)extRule.OffsetY))
            {
                VIntervalScale = (float)extRule.VIntervalScale,
                VOffset = (float)extRule.VOffset - sampler.FromS,
                Key = extRule.Key,
            };
            extrusionsOut.Add(extrusion);
        }
    }

    private static List<Vector3> SamplePoseCurvePoints(
        IPoseCurve curve,
        in WorldPose junctionWorldPose,
        ChunkIndex referenceChunk)
    {
        List<Vector3> points = new();
        float segLen = curve.Length;
        if (segLen <= 1e-4f)
        {
            return points;
        }

        ICurveSampler sampler = new AdaptiveCurveSampler(4f, 0.02f, float.DegreesToRadians(3f), 0f, segLen);
        IReadOnlyList<float> sValues = sampler.Sample(curve, 0f);
        if (sValues.Count < 2)
        {
            ReadOnlySpan<float> fallback = [0f, segLen];
            for (int i = 0; i < fallback.Length; i++)
            {
                WorldPose wp = curve.GetPose(fallback[i]) * junctionWorldPose;
                points.Add(WorldCoordinateHelper.ToChunkRelativePosition(referenceChunk, wp));
            }
        }
        else
        {
            for (int i = 0; i < sValues.Count; i++)
            {
                WorldPose wp = curve.GetPose(sValues[i]) * junctionWorldPose;
                Vector3 rel = WorldCoordinateHelper.ToChunkRelativePosition(referenceChunk, wp);
                if (points.Count == 0 || 1e-4f < Vector3.DistanceSquared(points[^1], rel))
                {
                    points.Add(rel);
                }
            }
        }

        return points;
    }

    private static void AccumulateRelativeBounds(
        IReadOnlyList<Vector3> primaryChunkPoints,
        in Pose junctionPose,
        ref Vector3 min,
        ref Vector3 max,
        ref bool hasAnyPoint)
    {
        Pose invPose = Pose.Inverse(junctionPose);
        for (int i = 0; i < primaryChunkPoints.Count; i++)
        {
            Vector3 local = (new Pose(primaryChunkPoints[i]) * invPose).Position;
            min = Vector3.Min(min, local);
            max = Vector3.Max(max, local);
            hasAnyPoint = true;
        }
    }

    private static List<SplinePortWorldLocation> BuildJunctionPortLocations(
        string junctionId,
        JunctionTemplateDocument template,
        Junction junction)
    {
        List<SplinePortWorldLocation> locations = new();
        foreach (JunctionPortDefinition portDef in template.Ports)
        {
            if (junction.Ports.TryGetValue(portDef.Key, out NetworkPort? runtimePort))
            {
                WorldPose portWorldPose = runtimePort.Offset * junction.WorldPose;
                locations.Add(new SplinePortWorldLocation(
                    new PortReferenceModel(junctionId, PortTargetKind.JunctionPort, portDef.Key),
                    portWorldPose.Chunk,
                    portWorldPose.Pose.Position,
                    runtimePort.IsConnected));
            }
        }

        return locations;
    }

    private static SplinePortWorldLocation BuildPortLocation(PortReferenceModel portRef, SplineBase owner, NetworkPort port)
    {
        WorldPose portWorldPose = port.Offset * owner.WorldPose;
        return new SplinePortWorldLocation(portRef, portWorldPose.Chunk, portWorldPose.Pose.Position, port.IsConnected);
    }

    private static NetworkPort? ResolveRuntimePort(
        PortReferenceModel targetPort,
        IReadOnlyDictionary<string, List<SplineBase>> builtSplinesById,
        IReadOnlyDictionary<string, Junction> builtJunctionsById)
    {
        if (targetPort.Kind == PortTargetKind.JunctionPort)
        {
            if (builtJunctionsById.TryGetValue(targetPort.ElementId, out Junction? junc)
                && !string.IsNullOrEmpty(targetPort.PortKey)
                && junc.Ports.TryGetValue(targetPort.PortKey, out NetworkPort? jPort))
            {
                return jPort;
            }

            return null;
        }

        if (!builtSplinesById.TryGetValue(targetPort.ElementId, out List<SplineBase>? built) || built.Count == 0)
        {
            return null;
        }

        return targetPort.Kind switch
        {
            PortTargetKind.SplineInlet => built[0].Inlet,
            PortTargetKind.SplineOutlet => built[^1].Outlet,
            _ => null,
        };
    }
}
