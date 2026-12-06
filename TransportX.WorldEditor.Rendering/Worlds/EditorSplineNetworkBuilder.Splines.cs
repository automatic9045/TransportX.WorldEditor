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
    private static void BuildSingleSpline(
        WorldProject project,
        EditorWorld world,
        SplinePlacementNode node,
        IGraphicsHost graphicsHost,
        IPhysicsHost physicsHost,
        IModelCollection models,
        IErrorCollector errorCollector,
        IReadOnlyDictionary<string, LaneLayout> runtimeLayouts,
        IReadOnlyDictionary<string, CrossSection> runtimeCrossSections,
        IReadOnlyDictionary<LaneTrafficGroup, Vector4> groupColors,
        HashSet<IModel> sharedBundleModels,
        Dictionary<string, List<SplineBase>> builtSplinesById,
        IReadOnlyDictionary<string, Junction> builtJunctionsById,
        BuiltSplineNetworkResult result)
    {
        SplineTemplateDocument? templateDoc = null;
        if (!string.IsNullOrEmpty(node.TemplateKey))
        {
            project.SplineTemplates.TryGetValue(node.TemplateKey, out templateDoc);
        }

        LaneLayout outletLayout = templateDoc is not null
            && !string.IsNullOrEmpty(templateDoc.OutletLayoutKey)
            && runtimeLayouts.TryGetValue(templateDoc.OutletLayoutKey, out LaneLayout? resolvedLayout)
            ? resolvedLayout
            : new LaneLayout();

        WorldPose startPose = WorldCoordinateHelper.ToWorldPose(new WorldPoseDegreesModel(node.Origin.Chunk, node.Origin.Pose));
        NetworkPort? sourcePort = null;

        if (node.Origin.Kind == SplineOriginKind.FromSplineOutlet && !string.IsNullOrEmpty(node.Origin.SourceNodeId))
        {
            if (builtSplinesById.TryGetValue(node.Origin.SourceNodeId, out List<SplineBase>? prevBuilt) && 0 < prevBuilt.Count)
            {
                SplineBase prevTail = prevBuilt[^1];
                NetworkPort prevOutlet = prevTail.Outlet;
                startPose = prevOutlet.Offset * prevTail.WorldPose;
                if (ReferenceEquals(prevOutlet.Layout, outletLayout) && !prevOutlet.IsConnected)
                {
                    sourcePort = prevOutlet;
                }
                else
                {
                    errorCollector.Report(new Error(
                        ErrorLevel.Warning,
                        $"スプライン '{node.Id}' の出口レイアウトが接続元 '{node.Origin.SourceNodeId}' と同一インスタンスでないため非接続状態でプレビューします。",
                        node.Id));
                }
            }
            else
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"スプライン '{node.Id}' の接続元 '{node.Origin.SourceNodeId}' が未構築です。",
                    node.Id));
            }
        }
        else if (node.Origin.Kind == SplineOriginKind.FromJunctionPort && !string.IsNullOrEmpty(node.Origin.SourceNodeId))
        {
            if (builtJunctionsById.TryGetValue(node.Origin.SourceNodeId, out Junction? prevJunction)
                && !string.IsNullOrEmpty(node.Origin.SourcePortKey)
                && prevJunction.Ports.TryGetValue(node.Origin.SourcePortKey, out NetworkPort? jPort))
            {
                Pose connPose = prevJunction.GetConnectionPose(jPort, Pose.CreateRotationY(float.Pi));
                startPose = prevJunction.WorldPose.ChangePose(connPose);
                if (ReferenceEquals(jPort.Layout, outletLayout) && !jPort.IsConnected)
                {
                    sourcePort = jPort;
                }
                else if (LayoutsEquivalent(jPort.Layout, outletLayout) && !jPort.IsConnected)
                {
                    outletLayout = jPort.Layout;
                    sourcePort = jPort;
                }
                else
                {
                    errorCollector.Report(new Error(
                        ErrorLevel.Warning,
                        $"スプライン '{node.Id}' をジャンクションポート '{node.Origin.SourceNodeId}.{node.Origin.SourcePortKey}' へ非接続状態でプレビューします。",
                        node.Id));
                }
            }
            else
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Warning,
                    $"スプライン '{node.Id}' の接続元ジャンクション '{node.Origin.SourceNodeId}.{node.Origin.SourcePortKey}' が未構築です。",
                    node.Id));
            }
        }

        SplineFactory factory = new(startPose, outletLayout, sourcePort)
        {
            DebugName = node.Key ?? node.Id,
        };

        Dictionary<string, double> anchors = new(StringComparer.Ordinal);
        foreach (SplineCurveSegment curveSeg in node.Curves)
        {
            float length = float.Max(0.01f, (float)curveSeg.Length);
            switch (curveSeg.Kind)
            {
                case SplineCurveSegmentKind.ByRadius:
                    if (1e-6 < double.Abs(curveSeg.Value))
                    {
                        factory.Curves.ByRadius((float)curveSeg.Value, length);
                    }
                    else
                    {
                        factory.Curves.Straight(length);
                    }
                    break;

                case SplineCurveSegmentKind.ByCurvature:
                    factory.Curves.ByCurvature((float)curveSeg.Value, length);
                    break;

                default:
                    factory.Curves.Straight(length);
                    break;
            }

            if (!string.IsNullOrEmpty(curveSeg.OutputAnchorId))
            {
                anchors[curveSeg.OutputAnchorId] = factory.Curves.S;
            }
        }

        foreach (SplineGradientSegment gradSeg in node.Gradients)
        {
            float length = float.Max(0.01f, (float)gradSeg.Length);
            switch (gradSeg.Kind)
            {
                case SplineGradientSegmentKind.Constant:
                    factory.Gradients.Constant(length);
                    break;
                case SplineGradientSegmentKind.TransitionByRadian:
                    factory.Gradients.TransitionBy((float)gradSeg.Delta, length);
                    break;
                case SplineGradientSegmentKind.TransitionByDegree:
                    factory.Gradients.TransitionBy((float)(gradSeg.Delta / 180.0 * double.Pi), length);
                    break;
                case SplineGradientSegmentKind.TransitionByPercent:
                    factory.Gradients.TransitionBy((float)double.Atan(gradSeg.Delta / 100.0), length);
                    break;
                case SplineGradientSegmentKind.TransitionByPermil:
                    factory.Gradients.TransitionBy((float)double.Atan(gradSeg.Delta / 1000.0), length);
                    break;
            }

            if (!string.IsNullOrEmpty(gradSeg.OutputAnchorId))
            {
                anchors[gradSeg.OutputAnchorId] = factory.Gradients.S;
            }
        }

        foreach (SplineCantSegment cantSeg in node.Cants)
        {
            float length = float.Max(0.01f, (float)cantSeg.Length);
            switch (cantSeg.Kind)
            {
                case SplineCantSegmentKind.Constant:
                    factory.Cants.Constant(length);
                    break;
                case SplineCantSegmentKind.TransitionToRadian:
                    factory.Cants.TransitionTo((float)cantSeg.Target, length);
                    break;
                case SplineCantSegmentKind.TransitionToDegree:
                    factory.Cants.TransitionTo((float)(cantSeg.Target / 180.0 * double.Pi), length);
                    break;
                case SplineCantSegmentKind.TransitionToPercent:
                    factory.Cants.TransitionTo((float)double.Atan(cantSeg.Target / 100.0), length);
                    break;
                case SplineCantSegmentKind.TransitionToHeight:
                    double gauge = 1e-6 < double.Abs(cantSeg.Gauge) ? cantSeg.Gauge : 1.0;
                    double ratio = double.Clamp(cantSeg.Target / gauge, -1.0, 1.0);
                    factory.Cants.TransitionTo((float)double.Asin(ratio), length);
                    break;
            }

            if (!string.IsNullOrEmpty(cantSeg.OutputAnchorId))
            {
                anchors[cantSeg.OutputAnchorId] = factory.Cants.S;
            }
        }

        double totalSplineLength = factory.Curves.S;
        if (node.ConnectBezier is not null)
        {
            NetworkPort? targetPort = ResolveRuntimePort(node.ConnectBezier.TargetPort, builtSplinesById, builtJunctionsById);
            if (targetPort is not null && outletLayout.CanConnectTo(targetPort.Layout) && !targetPort.IsConnected)
            {
                factory.InterpolateByBezier(targetPort, (float)node.ConnectBezier.HandleScale, out float bezierEndS);
                totalSplineLength = double.Max(totalSplineLength, bezierEndS);
                if (!string.IsNullOrEmpty(node.ConnectBezier.OutputAnchorId))
                {
                    anchors[node.ConnectBezier.OutputAnchorId] = bezierEndS;
                }
            }
            else if (targetPort is not null && !outletLayout.CanConnectTo(targetPort.Layout))
            {
                errorCollector.Report(new Error(
                    ErrorLevel.Error,
                    $"スプライン '{node.Id}' の ConnectBezier 先ポート ({node.ConnectBezier.TargetPort.ElementId}) と LaneLayout が互換ではありません。",
                    node.Id));
            }
        }

        if (factory.Curves.Spans.Count == 0 && node.ConnectBezier is null)
        {
            return;
        }

        // Template extrusions and props
        if (templateDoc is not null)
        {
            foreach (SplineTemplateExtrusionRule extRule in templateDoc.Extrusions)
            {
                AddExtrusionToFactory(
                    factory,
                    extRule.Key,
                    extRule.CrossSectionKey,
                    extRule.OffsetX,
                    extRule.OffsetY,
                    extRule.BaseInterval,
                    extRule.MaxDeviation,
                    extRule.MaxAngleDeltaDeg,
                    extRule.VIntervalScale,
                    extRule.VOffset,
                    extRule.From,
                    float.MaxValue,
                    runtimeCrossSections);
            }

            foreach (SplineTemplatePropRule propRule in templateDoc.Props)
            {
                AddPropToFactory(
                    factory,
                    propRule.Key,
                    propRule.ModelKeys,
                    propRule.Pose,
                    propRule.From,
                    propRule.Span,
                    propRule.Interval,
                    int.MaxValue,
                    totalSplineLength,
                    node.Id,
                    errorCollector,
                    models,
                    physicsHost);
            }
        }

        // Instance extrusions and props
        foreach (CurveExtrusionPlacementRule extRule in node.Extrusions)
        {
            if (!extRule.From.TryResolve(anchors, out double resolvedFrom))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"スプライン '{node.Id}' の PutExtrusion.From アンカー '{extRule.From.AnchorId}' が未定義です。", node.Id));
                continue;
            }

            double resolvedTo = float.MaxValue;
            if (extRule.To.HasValue)
            {
                if (!extRule.To.Value.TryResolve(anchors, out double toVal))
                {
                    errorCollector.Report(new Error(ErrorLevel.Warning, $"スプライン '{node.Id}' の PutExtrusion.To アンカー '{extRule.To.Value.AnchorId}' が未定義です。", node.Id));
                    continue;
                }

                resolvedTo = toVal;
            }

            AddExtrusionToFactory(
                factory,
                extRule.Key,
                extRule.CrossSectionKey,
                extRule.OffsetX,
                extRule.OffsetY,
                extRule.BaseInterval,
                extRule.MaxDeviation,
                extRule.MaxAngleDeltaDeg,
                extRule.VIntervalScale,
                extRule.VOffset,
                resolvedFrom,
                resolvedTo,
                runtimeCrossSections);
        }

        foreach (SplineInstancePropRule propRule in node.Props)
        {
            if (!propRule.From.TryResolve(anchors, out double resolvedFrom))
            {
                errorCollector.Report(new Error(ErrorLevel.Warning, $"スプライン '{node.Id}' の PutProp.From アンカー '{propRule.From.AnchorId}' が未定義です。", node.Id));
                continue;
            }

            AddPropToFactory(
                factory,
                propRule.Key,
                propRule.ModelKeys,
                propRule.Pose,
                resolvedFrom,
                propRule.Span,
                propRule.Interval,
                propRule.Count,
                totalSplineLength,
                node.Id,
                errorCollector,
                models,
                physicsHost);
        }

        // Apply SkipProp & SkipExtrusion rules matching SplineFactoryCommand logic
        ApplyPropSkips(factory, node.PropSkips, anchors);
        ApplyExtrusionSkips(factory, node.ExtrusionSkips, anchors);

        List<SplineBase> builtSegments;
        try
        {
            builtSegments = factory.Build(graphicsHost.Device, physicsHost);
        }
        catch (Exception ex)
        {
            errorCollector.Report(new Error(ErrorLevel.Error, $"スプライン '{node.Id}' の 3D 構築に失敗しました: {ex.Message}", node.Id));
            return;
        }

        if (builtSegments.Count == 0)
        {
            return;
        }

        builtSplinesById[node.Id] = builtSegments;

        float totalLength = 0f;
        HashSet<IModel> seenProceduralModels = new(ReferenceEqualityComparer.Instance);
        foreach (SplineBase seg in builtSegments)
        {
            Chunk chunk = world.Chunks.GetOrAddFor(seg);
            chunk.Network.Add(seg);
            result.TrackNetworkElement(seg);
            totalLength += seg.Length;

            foreach (ILanePath lanePath in seg.Paths)
            {
                lanePath.DebugColor = groupColors.TryGetValue(lanePath.AllowedTraffic, out Vector4 col) ? col : Vector4.One;
            }

            foreach (TransformedModel tm in seg.Models)
            {
                if (tm is not MergedStaticTransformedModel && !sharedBundleModels.Contains(tm.Resource.Model) && seenProceduralModels.Add(tm.Resource.Model))
                {
                    result.TrackProceduralResource(tm.Resource);
                }
            }
        }

        // Sample centerline points, inlet/outlet ports, and resolved anchor locations for overlays & picking
        SplineBase head = builtSegments[0];
        SplineBase tail = builtSegments[^1];
        ChunkIndex primaryChunk = head.WorldPose.Chunk;
        List<Vector3> centerlinePoints = SampleCenterlinePoints(builtSegments, primaryChunk);

        List<SplinePortWorldLocation> ports = new()
        {
            BuildPortLocation(new PortReferenceModel(node.Id, PortTargetKind.SplineInlet), head, head.Inlet),
            BuildPortLocation(new PortReferenceModel(node.Id, PortTargetKind.SplineOutlet), tail, tail.Outlet),
        };

        List<SplineAnchorWorldLocation> anchorLocations = BuildAnchorLocations(builtSegments, anchors);

        result.Entries[node.Id] = new SplineRenderEntry(
            node,
            builtSegments,
            totalLength,
            anchors,
            ports,
            anchorLocations,
            primaryChunk,
            centerlinePoints);
    }

    private static List<Vector3> SampleCenterlinePoints(IReadOnlyList<SplineBase> segments, ChunkIndex referenceChunk)
    {
        List<Vector3> points = new();
        foreach (SplineBase seg in segments)
        {
            float segLen = seg.Length;
            ICurveSampler sampler = new AdaptiveCurveSampler(4f, 0.02f, float.DegreesToRadians(3f), 0f, segLen);
            IReadOnlyList<float> sValues = sampler.Sample(seg, 0f);
            if (sValues.Count < 2)
            {
                float stepEnd = float.Max(0f, segLen);
                ReadOnlySpan<float> fallback = stepEnd <= 0f ? [0f] : [0f, stepEnd];
                for (int i = 0; i < fallback.Length; i++)
                {
                    AddSampledPoint(seg, fallback[i], referenceChunk, points);
                }
            }
            else
            {
                for (int i = 0; i < sValues.Count; i++)
                {
                    AddSampledPoint(seg, sValues[i], referenceChunk, points);
                }
            }
        }

        return points;
    }

    private static void AddSampledPoint(SplineBase seg, float s, ChunkIndex referenceChunk, List<Vector3> points)
    {
        Pose localPose = seg.GetPose(s);
        WorldPose wp = localPose * seg.WorldPose;
        Vector3 rel = WorldCoordinateHelper.ToChunkRelativePosition(referenceChunk, wp);
        if (points.Count == 0 || 1e-4f < Vector3.DistanceSquared(points[^1], rel))
        {
            points.Add(rel);
        }
    }

    private static List<SplineAnchorWorldLocation> BuildAnchorLocations(
        IReadOnlyList<SplineBase> segments,
        IReadOnlyDictionary<string, double> anchors)
    {
        List<SplineAnchorWorldLocation> result = new();
        foreach (KeyValuePair<string, double> kvp in anchors)
        {
            double remaining = kvp.Value;
            SplineBase targetSeg = segments[^1];
            float localS = targetSeg.Length;

            foreach (SplineBase seg in segments)
            {
                if (remaining <= seg.Length + 1e-3)
                {
                    targetSeg = seg;
                    localS = float.Clamp((float)remaining, 0f, seg.Length);
                    break;
                }

                remaining -= seg.Length;
            }

            Pose poseOnSeg = targetSeg.GetPose(localS);
            WorldPose wp = poseOnSeg * targetSeg.WorldPose;
            result.Add(new SplineAnchorWorldLocation(kvp.Key, kvp.Value, wp.Chunk, wp.Pose.Position));
        }

        return result;
    }

    private static void AddExtrusionToFactory(
        SplineFactory factory,
        string? key,
        string crossSectionKey,
        double offsetX,
        double offsetY,
        double baseInterval,
        double maxDeviation,
        double maxAngleDeltaDeg,
        double vIntervalScale,
        double vOffset,
        double fromS,
        double toS,
        IReadOnlyDictionary<string, CrossSection> runtimeCrossSections)
    {
        if (!runtimeCrossSections.TryGetValue(crossSectionKey, out CrossSection? cs))
        {
            cs = CrossSection.Empty;
        }

        float clampedInterval = float.Max(0.25f, (float)baseInterval);
        float clampedDeviation = float.Max(0.001f, (float)maxDeviation);
        float angleRad = (float)(float.Max(0.1f, (float)maxAngleDeltaDeg) * (float.Pi / 180f));
        float clampedTo = (float)double.Min(toS, float.MaxValue);
        AdaptiveCurveSampler sampler = new(clampedInterval, clampedDeviation, angleRad, (float)fromS, clampedTo);
        SplineExtrusion extrusion = new(cs, sampler, new Vector2((float)offsetX, (float)offsetY))
        {
            VIntervalScale = (float)vIntervalScale,
            VOffset = (float)vOffset - sampler.FromS,
            Key = key,
        };
        factory.Extrusions.Add(extrusion);
    }

    public const int MaxPreviewPropInstancesPerRule = 500;

    public static int ClampPreviewPropCount(
        double fromS,
        double totalLength,
        double interval,
        int requestedCount,
        string ownerLabel,
        string? ruleKey,
        IErrorCollector errorCollector)
    {
        ArgumentNullException.ThrowIfNull(errorCollector);

        double effectiveInterval = double.Max(0.1, interval);
        double remaining = double.Max(0.0, totalLength - fromS);
        long estimated = (long)double.Floor(remaining / effectiveInterval) + 1;
        long actual = long.Min(requestedCount, estimated);
        if (MaxPreviewPropInstancesPerRule < actual)
        {
            errorCollector.Report(new Error(
                ErrorLevel.Warning,
                $"'{ownerLabel}' のプロップ配置 '{ruleKey ?? "(無名)"}' は推定 {actual} 個となるため、プレビューでは上限 {MaxPreviewPropInstancesPerRule} 個まで表示します（スクリプト出力には元の設定値が反映されます）。",
                ownerLabel));
            return MaxPreviewPropInstancesPerRule;
        }

        return requestedCount;
    }

    private static void AddPropToFactory(
        SplineFactory factory,
        string? key,
        IReadOnlyList<string> modelKeys,
        PoseDegreesModel localPoseModel,
        double fromS,
        double span,
        double interval,
        int count,
        double totalLength,
        string ownerLabel,
        IErrorCollector errorCollector,
        IModelCollection models,
        IPhysicsHost physicsHost)
    {
        if (modelKeys.Count == 0)
        {
            return;
        }

        int previewCount = ClampPreviewPropCount(fromS, totalLength, interval, count, ownerLabel, key, errorCollector);

        SixDoF six = SixDoF.FromDegrees(
            (float)localPoseModel.X,
            (float)localPoseModel.Y,
            (float)localPoseModel.Z,
            (float)localPoseModel.RotationX,
            (float)localPoseModel.RotationY,
            (float)localPoseModel.RotationZ);
        Pose pose = six.ToPose();

        List<TransformedModelTemplate> templates = new(modelKeys.Count);
        foreach (string mk in modelKeys)
        {
            ModelResourceSet modelRes = models.TryGetModel(mk, out ModelResourceSet found) ? found : ModelResourceSet.Empty();
            templates.Add(StaticTransformedModelTemplate.CreateStaticOrNonCollision(physicsHost, modelRes, pose));
        }

        SplineProp prop = new(templates, (float)fromS, (float)span, (float)interval, previewCount)
        {
            Key = key,
        };
        factory.Props.Add(prop);
    }

    private static void ApplyPropSkips(
        SplineFactory factory,
        IReadOnlyList<SplineSkipRule> skips,
        IReadOnlyDictionary<string, double> anchors)
    {
        foreach (SplineSkipRule skip in skips)
        {
            double rawFrom = 0.0;
            double rawTo = float.MaxValue;
            if (skip.From.HasValue && !skip.From.Value.TryResolve(anchors, out rawFrom))
            {
                continue;
            }

            if (skip.To.HasValue && !skip.To.Value.TryResolve(anchors, out rawTo))
            {
                continue;
            }

            if (rawTo <= rawFrom)
            {
                continue;
            }

            float skipFrom = (float)rawFrom;
            float skipTo = (float)double.Min(rawTo, float.MaxValue);

            for (int i = factory.Props.Count - 1; 0 <= i; i--)
            {
                SplineProp prop = factory.Props[i];
                if (!string.Equals(prop.Key, skip.Key, StringComparison.Ordinal))
                {
                    continue;
                }

                if (prop.Count <= 0 || skipTo < prop.From)
                {
                    continue;
                }

                if (prop.Count < int.MaxValue && prop.From + prop.Interval * (prop.Count - 1) < skipFrom)
                {
                    continue;
                }

                factory.Props.RemoveAt(i);
                int insertIndex = i;

                int beforeCount;
                if (skipFrom <= prop.From)
                {
                    beforeCount = 0;
                }
                else
                {
                    float rawBefore = float.Ceiling((skipFrom - prop.From) / prop.Interval);
                    beforeCount = prop.Count <= rawBefore ? prop.Count : (int)rawBefore;
                }

                if (0 < beforeCount)
                {
                    SplineProp beforeProp = new(prop.Models, prop.From, prop.Span, prop.Interval, beforeCount)
                    {
                        Key = prop.Key,
                    };
                    factory.Props.Insert(insertIndex++, beforeProp);
                }

                float rawResume = skipTo < prop.From ? 0f : float.Floor((skipTo - prop.From) / prop.Interval) + 1f;
                if (rawResume < prop.Count)
                {
                    int resumeIdx = (int)rawResume;
                    int afterCount = prop.Count == int.MaxValue ? int.MaxValue : prop.Count - resumeIdx;
                    float afterFrom = prop.From + prop.Interval * resumeIdx;

                    TransformedModelTemplate[] rotated = new TransformedModelTemplate[prop.Models.Count];
                    for (int j = 0; j < rotated.Length; j++)
                    {
                        rotated[j] = prop.Models[(j + resumeIdx) % rotated.Length];
                    }

                    SplineProp afterProp = new(rotated, afterFrom, prop.Span, prop.Interval, afterCount)
                    {
                        Key = prop.Key,
                    };
                    factory.Props.Insert(insertIndex, afterProp);
                }
            }
        }
    }

    private static void ApplyExtrusionSkips(
        SplineFactory factory,
        IReadOnlyList<SplineSkipRule> skips,
        IReadOnlyDictionary<string, double> anchors)
    {
        foreach (SplineSkipRule skip in skips)
        {
            double rawFrom = 0.0;
            double rawTo = float.MaxValue;
            if (skip.From.HasValue && !skip.From.Value.TryResolve(anchors, out rawFrom))
            {
                continue;
            }

            if (skip.To.HasValue && !skip.To.Value.TryResolve(anchors, out rawTo))
            {
                continue;
            }

            if (rawTo <= rawFrom)
            {
                continue;
            }

            float skipFrom = float.Max(0f, (float)rawFrom);
            float skipTo = (float)double.Min(rawTo, float.MaxValue);

            for (int i = factory.Extrusions.Count - 1; 0 <= i; i--)
            {
                SplineExtrusion ext = factory.Extrusions[i];
                if (!string.Equals(ext.Key, skip.Key, StringComparison.Ordinal))
                {
                    continue;
                }

                float samplerFrom = ext.Sampler.FromS;
                float samplerTo = ext.Sampler.ToS;
                if (skipTo <= samplerFrom || samplerTo <= skipFrom)
                {
                    continue;
                }

                factory.Extrusions.RemoveAt(i);
                int insertIndex = i;

                if (1e-3f < skipFrom - samplerFrom)
                {
                    ICurveSampler beforeSampler = BoundedCurveSampler.Create(ext.Sampler, samplerFrom, skipFrom);
                    SplineExtrusion beforeExt = new(ext.CrossSection, beforeSampler, ext.Offset)
                    {
                        VIntervalScale = ext.VIntervalScale,
                        VOffset = ext.VOffset,
                        Key = ext.Key,
                    };
                    factory.Extrusions.Insert(insertIndex++, beforeExt);
                }

                if (1e-3f < samplerTo - skipTo)
                {
                    ICurveSampler afterSampler = BoundedCurveSampler.Create(ext.Sampler, skipTo, samplerTo);
                    SplineExtrusion afterExt = new(ext.CrossSection, afterSampler, ext.Offset)
                    {
                        VIntervalScale = ext.VIntervalScale,
                        VOffset = ext.VOffset,
                        Key = ext.Key,
                    };
                    factory.Extrusions.Insert(insertIndex, afterExt);
                }
            }
        }
    }
}
