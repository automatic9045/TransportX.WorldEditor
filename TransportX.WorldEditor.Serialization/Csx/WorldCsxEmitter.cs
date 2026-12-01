using System;
using System.Collections.Generic;
using System.Linq;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Emits canonical <c>World.csx</c> placement scripts from a <see cref="WorldPlacementDocument"/>
/// in topological network order with reusable factory variables and id-less <c>// &lt;user-prebuild&gt;</c> blocks.
/// </summary>
internal static class WorldCsxEmitter
{
    public static string Generate(
        WorldPlacementDocument document,
        IEnumerable<string> templateLoadPaths,
        string editorCsxLoadPath = "__Editor.csx",
        string initLoadPath = "Init.csx")
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(templateLoadPaths);

        List<string> loads = new();
        HashSet<string> seenLoads = new(StringComparer.OrdinalIgnoreCase);

        void AddLoad(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seenLoads.Add(path.Replace('\\', '/')))
            {
                loads.Add(path.Replace('\\', '/'));
            }
        }

        AddLoad(editorCsxLoadPath);
        AddLoad(initLoadPath);
        foreach (string templatePath in templateLoadPaths)
        {
            AddLoad(templatePath);
        }

        foreach (string extra in document.ExtraLoadScripts)
        {
            AddLoad(extra);
        }

        CsxCodeWriter writer = new();

        WorldPoseDegreesModel cam = document.Camera.Pose;
        writer.AppendCall(
            CsxApiSymbols.Camera,
            CsxApiSymbols.Locate,
            CsxCodeWriter.FormatInt(cam.Chunk.X),
            CsxCodeWriter.FormatInt(cam.Chunk.Z),
            CsxCodeWriter.FormatPoseArgs(cam.LocalPose));

        if (document.Avatar is not null && !string.IsNullOrEmpty(document.Avatar.XmlPath))
        {
            writer.AppendCall(CsxApiSymbols.Avatar, CsxApiSymbols.Load, CsxCodeWriter.FormatString(document.Avatar.XmlPath));
            if (document.Avatar.InitialPose.HasValue)
            {
                WorldPoseDegreesModel ap = document.Avatar.InitialPose.Value;
                writer.AppendCall(
                    CsxApiSymbols.Avatar,
                    CsxApiSymbols.Locate,
                    CsxCodeWriter.FormatInt(ap.Chunk.X),
                    CsxCodeWriter.FormatInt(ap.Chunk.Z),
                    CsxCodeWriter.FormatPoseArgs(ap.LocalPose));
            }
        }

        if (!string.IsNullOrEmpty(document.EnvironmentPath))
        {
            writer.AppendCall(CsxApiSymbols.Environment, CsxApiSymbols.SetDefault, CsxCodeWriter.FormatString(document.EnvironmentPath));
        }

        DirectionalLightModel light = document.DirectionalLight;
        writer.AppendCall(CsxApiSymbols.DirectionalLight, CsxApiSymbols.SetColor, CsxCodeWriter.FormatString(light.ColorHex));
        writer.AppendCall(
            CsxApiSymbols.DirectionalLight,
            CsxApiSymbols.SetDirection,
            CsxCodeWriter.FormatNumber(light.DirectionX),
            CsxCodeWriter.FormatNumber(light.DirectionY),
            CsxCodeWriter.FormatNumber(light.DirectionZ));
        writer.AppendCall(CsxApiSymbols.DirectionalLight, CsxApiSymbols.SetIntensity, CsxCodeWriter.FormatNumber(light.Intensity));

        foreach (string bg in document.BackgroundModels)
        {
            writer.AppendCall(CsxApiSymbols.Background, CsxApiSymbols.Add, CsxCodeWriter.FormatString(bg));
        }

        if (0 < document.Props.Count)
        {
            writer.AppendBlankLine();
            foreach (ChunkPropPlacement prop in document.Props)
            {
                writer.AppendDisplayDirective(prop.DisplayName);
                writer.AppendCall(
                    CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(prop.Chunk.X), CsxCodeWriter.FormatInt(prop.Chunk.Z)),
                    CsxApiSymbols.PutProp,
                    CsxCodeWriter.FormatString(prop.ModelKey),
                    CsxCodeWriter.FormatPoseArgs(prop.Pose));
            }
        }

        Dictionary<string, SplinePlacementNode> splineById = document.Splines.ToDictionary(s => s.Id, StringComparer.Ordinal);
        Dictionary<string, JunctionPlacementNode> junctionById = document.Junctions.ToDictionary(j => j.Id, StringComparer.Ordinal);
        NetworkTopologicalSortResult sort = NetworkTopologicalSorter.Sort(document);

        List<NetworkNodeRef> ordered = new(sort.OrderedNodes);
        HashSet<string> emittedIds = new(ordered.Select(n => n.Id), StringComparer.Ordinal);
        foreach (SplinePlacementNode s in document.Splines)
        {
            if (emittedIds.Add(s.Id))
            {
                ordered.Add(new NetworkNodeRef(false, s.Id));
            }
        }

        foreach (JunctionPlacementNode j in document.Junctions)
        {
            if (emittedIds.Add(j.Id))
            {
                ordered.Add(new NetworkNodeRef(true, j.Id));
            }
        }

        HashSet<string> declaredAnchors = new(StringComparer.Ordinal);
        Dictionary<string, string> splineKeyById = new(StringComparer.Ordinal);
        Dictionary<string, string> junctionKeyById = new(StringComparer.Ordinal);

        foreach (SplinePlacementNode s in document.Splines)
        {
            splineKeyById[s.Id] = !string.IsNullOrWhiteSpace(s.Key) ? s.Key : s.Id;
        }

        foreach (JunctionPlacementNode j in document.Junctions)
        {
            junctionKeyById[j.Id] = !string.IsNullOrWhiteSpace(j.Key) ? j.Key : j.Id;
        }

        bool declaredSplineFactory = false;
        bool declaredJunctionFactory = false;

        foreach (NetworkNodeRef item in ordered)
        {
            writer.AppendBlankLine();
            if (!item.IsJunction)
            {
                SplinePlacementNode spline = splineById[item.Id];
                string effectiveKey = splineKeyById[spline.Id];
                bool declareFactory = !declaredSplineFactory;
                declaredSplineFactory = true;
                EmitSplineNode(writer, spline, CsxApiSymbols.SplineFactoryVar, declareFactory, effectiveKey, splineKeyById, junctionKeyById, declaredAnchors);
            }
            else
            {
                JunctionPlacementNode junction = junctionById[item.Id];
                string effectiveKey = junctionKeyById[junction.Id];
                bool declareFactory = !declaredJunctionFactory;
                declaredJunctionFactory = true;
                EmitJunctionNode(writer, junction, CsxApiSymbols.JunctionFactoryVar, declareFactory, effectiveKey, splineKeyById, junctionKeyById);
            }
        }

        if (0 < document.Connections.Count)
        {
            writer.AppendBlankLine();
            foreach (ExplicitPortConnection conn in document.Connections)
            {
                writer.AppendCall(
                    CsxApiSymbols.Network,
                    CsxApiSymbols.Connect,
                    FormatPortReference(conn.From, splineKeyById, junctionKeyById),
                    FormatPortReference(conn.To, splineKeyById, junctionKeyById));
            }
        }

        return RoslynCsxHelpers.WrapCanonicalCsxFile(loads, writer.ToCode(), document.UserCode);
    }

    private static void EmitSplineNode(
        CsxCodeWriter writer,
        SplinePlacementNode spline,
        string factoryVar,
        bool declareFactory,
        string effectiveKey,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys,
        HashSet<string> declaredAnchors)
    {
        writer.AppendDisplayDirective(spline.DisplayName);

        string originExpr = spline.Origin.Kind switch
        {
            SplineOriginKind.ChunkPose => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(spline.Origin.Chunk.X), CsxCodeWriter.FormatInt(spline.Origin.Chunk.Z)),
                CsxApiSymbols.BeginSpline,
                CsxCodeWriter.FormatNullableString(spline.TemplateKey),
                CsxCodeWriter.FormatPoseArgs(spline.Origin.Pose)),

            SplineOriginKind.FromSplineOutlet => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkSplinesPath,
                    CsxCodeWriter.FormatString(splineKeys.TryGetValue(spline.Origin.SourceNodeId ?? string.Empty, out string? sv)
                        ? sv
                        : (spline.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoSpline,
                CsxCodeWriter.FormatNullableString(spline.TemplateKey)),

            SplineOriginKind.FromJunctionPort => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkJunctionsPath,
                    CsxCodeWriter.FormatString(junctionKeys.TryGetValue(spline.Origin.SourceNodeId ?? string.Empty, out string? jv)
                        ? jv
                        : (spline.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoSpline,
                CsxCodeWriter.FormatString(spline.Origin.SourcePortKey ?? string.Empty),
                CsxCodeWriter.FormatNullableString(spline.TemplateKey)),

            _ => throw new ArgumentOutOfRangeException(nameof(spline), spline.Origin.Kind, "未対応のスプライン起点種別です。"),
        };

        writer.AppendVarOrAssign(declareFactory, factoryVar, originExpr);
        writer.AppendAssignment($"{factoryVar}.{CsxApiSymbols.Key}", CsxCodeWriter.FormatString(effectiveKey));

        if (0 < spline.Curves.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Curves}");
            foreach (SplineCurveSegment seg in spline.Curves)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineCurveSegmentKind.Straight)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else
                {
                    string valStr = CsxCodeWriter.FormatNumber(seg.Value);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, valStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, valStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (0 < spline.Gradients.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Gradients}");
            foreach (SplineGradientSegment seg in spline.Gradients)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineGradientSegmentKind.Constant)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else
                {
                    string deltaStr = CsxCodeWriter.FormatNumber(seg.Delta);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, deltaStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, deltaStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (0 < spline.Cants.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Cants}");
            foreach (SplineCantSegment seg in spline.Cants)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineCantSegmentKind.Constant)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else if (seg.Kind == SplineCantSegmentKind.TransitionToHeight)
                {
                    string targetStr = CsxCodeWriter.FormatNumber(seg.Target);
                    string gaugeStr = CsxCodeWriter.FormatNumber(seg.Gauge);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, targetStr, gaugeStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, targetStr, gaugeStr, lenStr);
                    }
                }
                else
                {
                    string targetStr = CsxCodeWriter.FormatNumber(seg.Target);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, targetStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, targetStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (spline.ConnectBezier is not null)
        {
            SplineConnectBezierModel cb = spline.ConnectBezier;
            string portExpr = FormatPortReference(cb.TargetPort, splineKeys, junctionKeys);
            bool hasAnchor = !string.IsNullOrEmpty(cb.OutputAnchorId);
            bool hasScale = cb.HandleScale != 0.5;
            if (hasAnchor && hasScale)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatOutAnchor(cb.OutputAnchorId!, declaredAnchors), CsxCodeWriter.FormatNumber(cb.HandleScale));
            }
            else if (hasAnchor)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatOutAnchor(cb.OutputAnchorId!, declaredAnchors));
            }
            else if (hasScale)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatNumber(cb.HandleScale));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr);
            }
        }

        foreach (SplineSkipRule skip in spline.ExtrusionSkips)
        {
            EmitSkip(writer, factoryVar, CsxApiSymbols.SkipExtrusion, skip);
        }

        foreach (SplineSkipRule skip in spline.PropSkips)
        {
            EmitSkip(writer, factoryVar, CsxApiSymbols.SkipProp, skip);
        }

        foreach (CurveExtrusionPlacementRule ext in spline.Extrusions)
        {
            writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, factoryVar, ext));
        }

        foreach (SplineInstancePropRule prop in spline.Props)
        {
            EmitSplineProp(writer, factoryVar, prop);
        }

        EmitPreBuildAndBuild(writer, spline.PreBuildUserCode, factoryVar);
    }

    private static void EmitSplineProp(CsxCodeWriter writer, string factoryVar, SplineInstancePropRule prop)
    {
        string modelsArg = CsxCodeWriter.FormatStringArray(prop.ModelKeys);
        string poseArg = CsxCodeWriter.FormatPoseArgs(prop.Pose);
        string fromArg = DistanceExprCodec.Format(prop.From);
        string spanArg = CsxCodeWriter.FormatNumber(prop.Span);
        string intervalArg = CsxCodeWriter.FormatNumber(prop.Interval);
        bool hasCount = prop.Count < int.MaxValue;

        if (prop.Key is null)
        {
            if (hasCount)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, modelsArg, poseArg, fromArg, spanArg, intervalArg, CsxCodeWriter.FormatInt(prop.Count));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, modelsArg, poseArg, fromArg, spanArg, intervalArg);
            }
        }
        else
        {
            string keyArg = CsxCodeWriter.FormatString(prop.Key);
            if (hasCount)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, keyArg, modelsArg, poseArg, fromArg, spanArg, intervalArg, CsxCodeWriter.FormatInt(prop.Count));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, keyArg, modelsArg, poseArg, fromArg, spanArg, intervalArg);
            }
        }
    }

    private static void EmitJunctionNode(
        CsxCodeWriter writer,
        JunctionPlacementNode junction,
        string factoryVar,
        bool declareFactory,
        string effectiveKey,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys)
    {
        writer.AppendDisplayDirective(junction.DisplayName);

        string originExpr = junction.Origin.Kind switch
        {
            JunctionOriginKind.ChunkPose => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(junction.Origin.Chunk.X), CsxCodeWriter.FormatInt(junction.Origin.Chunk.Z)),
                CsxApiSymbols.PutJunction,
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatPoseArgs(junction.Origin.Pose)),

            JunctionOriginKind.FromSplineOutlet => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkSplinesPath,
                    CsxCodeWriter.FormatString(splineKeys.TryGetValue(junction.Origin.SourceNodeId ?? string.Empty, out string? sv)
                        ? sv
                        : (junction.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoJunction,
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatString(junction.Origin.TargetPortKey ?? string.Empty)),

            JunctionOriginKind.FromJunctionPort => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkJunctionsPath,
                    CsxCodeWriter.FormatString(junctionKeys.TryGetValue(junction.Origin.SourceNodeId ?? string.Empty, out string? jv)
                        ? jv
                        : (junction.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoJunction,
                CsxCodeWriter.FormatString(junction.Origin.SourcePortKey ?? string.Empty),
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatString(junction.Origin.TargetPortKey ?? string.Empty)),

            _ => throw new ArgumentOutOfRangeException(nameof(junction), junction.Origin.Kind, "未対応のジャンクション起点種別です。"),
        };

        writer.AppendVarOrAssign(declareFactory, factoryVar, originExpr);
        writer.AppendAssignment($"{factoryVar}.{CsxApiSymbols.Key}", CsxCodeWriter.FormatString(effectiveKey));

        foreach (JunctionStaticPropPlacement prop in junction.Props)
        {
            writer.AppendCall(
                factoryVar,
                CsxApiSymbols.PutProp,
                CsxCodeWriter.FormatString(prop.ModelKey),
                CsxCodeWriter.FormatPoseArgs(prop.Pose));
        }

        foreach (JunctionPathOverrideModel pathOverride in junction.PathOverrides)
        {
            string targetExpr = CsxCodeWriter.FormatIndexer($"{factoryVar}.{CsxApiSymbols.Paths}", CsxCodeWriter.FormatString(pathOverride.PathKey));
            if (pathOverride.TrafficDensityFactor.HasValue)
            {
                writer.AppendCall(targetExpr, CsxApiSymbols.TrafficDensity, CsxCodeWriter.FormatNumber(pathOverride.TrafficDensityFactor.Value));
            }

            foreach (CurveExtrusionPlacementRule ext in pathOverride.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, targetExpr, ext));
            }

            foreach (CurvePropPlacementRule prop in pathOverride.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, targetExpr, prop));
            }
        }

        foreach (JunctionCurveOverrideModel curveOverride in junction.CurveOverrides)
        {
            string targetExpr = CsxCodeWriter.FormatIndexer($"{factoryVar}.{CsxApiSymbols.Curves}", CsxCodeWriter.FormatString(curveOverride.CurveKey));
            foreach (CurveExtrusionPlacementRule ext in curveOverride.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, targetExpr, ext));
            }

            foreach (CurvePropPlacementRule prop in curveOverride.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, targetExpr, prop));
            }
        }

        EmitPreBuildAndBuild(writer, junction.PreBuildUserCode, factoryVar);
    }

    private static void EmitPreBuildAndBuild(CsxCodeWriter writer, string? preBuildCode, string factoryVar)
    {
        writer.AppendPreBuildBlock(preBuildCode);
        writer.AppendCall(factoryVar, CsxApiSymbols.Build);
    }

    private static void EmitSkip(CsxCodeWriter writer, string factoryVar, string method, SplineSkipRule skip)
    {
        string keyArg = CsxCodeWriter.FormatString(skip.Key);
        if (skip.From.HasValue && skip.To.HasValue)
        {
            writer.AppendCall(factoryVar, method, keyArg, DistanceExprCodec.Format(skip.From.Value), DistanceExprCodec.Format(skip.To.Value));
        }
        else
        {
            writer.AppendCall(factoryVar, method, keyArg);
        }
    }

    private static string FormatPortReference(
        PortReferenceModel portRef,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys)
    {
        if (portRef.Kind == PortTargetKind.SplineInlet || portRef.Kind == PortTargetKind.SplineOutlet)
        {
            string sKey = splineKeys.TryGetValue(portRef.ElementId, out string? resolved)
                ? resolved
                : portRef.ElementId;
            string sExpr = CsxCodeWriter.FormatIndexer(CsxApiSymbols.NetworkSplinesPath, CsxCodeWriter.FormatString(sKey));
            string endProp = portRef.Kind == PortTargetKind.SplineInlet ? CsxApiSymbols.Inlet : CsxApiSymbols.Outlet;
            return $"{sExpr}.{endProp}";
        }

        string jKey = junctionKeys.TryGetValue(portRef.ElementId, out string? jResolved)
            ? jResolved
            : portRef.ElementId;
        string jExpr = CsxCodeWriter.FormatIndexer(CsxApiSymbols.NetworkJunctionsPath, CsxCodeWriter.FormatString(jKey));
        return CsxCodeWriter.FormatIndexer($"{jExpr}.{CsxApiSymbols.Junction}.{CsxApiSymbols.Ports}", CsxCodeWriter.FormatString(portRef.PortKey ?? string.Empty));
    }
}
