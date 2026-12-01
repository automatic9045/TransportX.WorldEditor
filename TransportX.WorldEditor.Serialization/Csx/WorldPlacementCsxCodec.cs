using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;

namespace TransportX.WorldEditor.Serialization.Csx;

internal delegate bool TryParsePortRefDelegate(ExpressionSyntax expr, out PortReferenceModel? portRef);

/// <summary>
/// Shared AST parsers for <c>World.csx</c> global calls and spline/junction placement factory calls,
/// parameterized by <see cref="ICsxValueResolver"/> so <see cref="WorldCsxParser"/> and
/// <see cref="Import.CsxScriptImportEngine"/> execute identical parsing logic.
/// </summary>
internal static class WorldPlacementCsxCodec
{
    public static bool TryParseGlobalInvocation(
        string receiverName,
        InvocationExpressionSyntax call,
        ICsxValueResolver resolver,
        WorldPlacementDocument doc,
        TryParsePortRefDelegate tryParsePortRef,
        Func<string, string>? resolveAssetPath = null)
    {
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;
        Func<string, string> normalizePath = resolveAssetPath ?? (static p => p);

        switch (receiverName)
        {
            case CsxApiSymbols.Camera:
                if (method == CsxApiSymbols.Locate
                    && args.Count == 8
                    && resolver.TryGetInt(args[0].Expression, out int camCx)
                    && resolver.TryGetInt(args[1].Expression, out int camCz)
                    && resolver.TryReadPose6(args, 2, out PoseDegreesModel camPose))
                {
                    doc.Camera.Pose = new WorldPoseDegreesModel(new ChunkIndexModel(camCx, camCz), camPose);
                    return true;
                }
                return false;

            case CsxApiSymbols.Avatar:
                if (method == CsxApiSymbols.Load && args.Count == 1
                    && resolver.TryGetString(args[0].Expression, out string avatarPath))
                {
                    doc.Avatar ??= new AvatarSettingsModel();
                    doc.Avatar.XmlPath = normalizePath(avatarPath);
                    return true;
                }

                if (method == CsxApiSymbols.Locate
                    && (args.Count == 5 || args.Count == 8)
                    && resolver.TryGetInt(args[0].Expression, out int avCx)
                    && resolver.TryGetInt(args[1].Expression, out int avCz)
                    && resolver.TryReadPose3Or6(args, 2, out PoseDegreesModel avPose))
                {
                    doc.Avatar ??= new AvatarSettingsModel();
                    doc.Avatar.InitialPose = new WorldPoseDegreesModel(new ChunkIndexModel(avCx, avCz), avPose);
                    return true;
                }
                return false;

            case CsxApiSymbols.Environment:
                if (method == CsxApiSymbols.SetDefault && args.Count == 1
                    && resolver.TryGetString(args[0].Expression, out string envPath))
                {
                    doc.EnvironmentPath = normalizePath(envPath);
                    return true;
                }
                return false;

            case CsxApiSymbols.DirectionalLight:
                if (method == CsxApiSymbols.SetColor && args.Count == 1
                    && resolver.TryGetString(args[0].Expression, out string colorHex))
                {
                    doc.DirectionalLight.ColorHex = colorHex;
                    return true;
                }

                if (method == CsxApiSymbols.SetDirection
                    && args.Count == 3
                    && resolver.TryGetDouble(args[0].Expression, out double dx)
                    && resolver.TryGetDouble(args[1].Expression, out double dy)
                    && resolver.TryGetDouble(args[2].Expression, out double dz))
                {
                    doc.DirectionalLight.DirectionX = dx;
                    doc.DirectionalLight.DirectionY = dy;
                    doc.DirectionalLight.DirectionZ = dz;
                    return true;
                }

                if (method == CsxApiSymbols.SetIntensity && args.Count == 1
                    && resolver.TryGetDouble(args[0].Expression, out double intensity))
                {
                    doc.DirectionalLight.Intensity = intensity;
                    return true;
                }
                return false;

            case CsxApiSymbols.Background:
                if (method == CsxApiSymbols.Add && args.Count == 1
                    && resolver.TryGetString(args[0].Expression, out string bgKey))
                {
                    doc.BackgroundModels.Add(bgKey);
                    return true;
                }
                return false;

            case CsxApiSymbols.Network:
                if (method == CsxApiSymbols.Connect
                    && args.Count == 2
                    && tryParsePortRef(args[0].Expression, out PortReferenceModel? portA)
                    && tryParsePortRef(args[1].Expression, out PortReferenceModel? portB))
                {
                    doc.Connections.Add(new ExplicitPortConnection(portA!, portB!));
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    public static bool TryParseBeginSplineArgs(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        out string? templateKey,
        out PoseDegreesModel pose)
    {
        templateKey = null;
        pose = PoseDegreesModel.Identity;

        if (args.Count == 3 || args.Count == 6)
        {
            return resolver.TryReadPose3Or6(args, 0, out pose);
        }

        if ((args.Count == 4 || args.Count == 7)
            && resolver.TryGetNullableString(args[0].Expression, out templateKey))
        {
            return resolver.TryReadPose3Or6(args, 1, out pose);
        }

        return false;
    }

    public static bool TryApplySplineFactorySingleCall(
        InvocationExpressionSyntax call,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        TryParsePortRefDelegate tryParsePortRef,
        SplinePlacementNode node)
    {
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.ConnectBezier)
        {
            if (args.Count < 1 || 3 < args.Count)
            {
                return false;
            }

            if (!tryParsePortRef(args[0].Expression, out PortReferenceModel? targetPort))
            {
                return false;
            }

            string? anchorId = null;
            double handleScale = 0.5;

            if (args.Count == 2)
            {
                if (resolver.TryReadOutAnchor(args[1], out anchorId))
                {
                }
                else if (!resolver.TryGetDouble(args[1].Expression, out handleScale))
                {
                    return false;
                }
            }
            else if (args.Count == 3)
            {
                if (!resolver.TryReadOutAnchor(args[1], out anchorId)
                    || !resolver.TryGetDouble(args[2].Expression, out handleScale))
                {
                    return false;
                }
            }

            node.ConnectBezier = new SplineConnectBezierModel(targetPort!, handleScale, anchorId);
            return true;
        }

        if (method == CsxApiSymbols.PutProp)
        {
            string? key = null;
            int bodyStartIdx = 0;
            if (2 <= args.Count
                && resolver.TryGetNullableString(args[0].Expression, out string? maybeKey)
                && resolver.TryGetStringList(args[1].Expression, out _))
            {
                key = maybeKey;
                bodyStartIdx = 1;
            }

            if (!CurveRuleCsxCodec.TryParsePropBody(
                args,
                bodyStartIdx,
                resolver,
                anchorAliases,
                out List<string> models,
                out PoseDegreesModel pose,
                out AnchoredDistance from,
                out double span,
                out double interval,
                out int count))
            {
                return false;
            }

            SplineInstancePropRule rule = new()
            {
                Key = key,
                Pose = pose,
                From = from,
                Span = span,
                Interval = interval,
                Count = count,
            };
            rule.ModelKeys.AddRange(models);
            node.Props.Add(rule);
            return true;
        }

        if (method == CsxApiSymbols.SkipProp && TryParseSkipRule(args, resolver, anchorAliases, out SplineSkipRule? propSkip))
        {
            node.PropSkips.Add(propSkip!);
            return true;
        }

        if (method == CsxApiSymbols.PutExtrusion
            && CurveRuleCsxCodec.TryParseCurveExtrusion(args, resolver, anchorAliases, out CurveExtrusionPlacementRule? extRule))
        {
            node.Extrusions.Add(extRule!);
            return true;
        }

        if (method == CsxApiSymbols.SkipExtrusion && TryParseSkipRule(args, resolver, anchorAliases, out SplineSkipRule? extSkip))
        {
            node.ExtrusionSkips.Add(extSkip!);
            return true;
        }

        return false;
    }

    public static bool TryApplyJunctionFactorySingleCall(
        InvocationExpressionSyntax call,
        ICsxValueResolver resolver,
        JunctionPlacementNode node)
    {
        if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
            && (call.ArgumentList.Arguments.Count == 4 || call.ArgumentList.Arguments.Count == 7)
            && resolver.TryGetString(call.ArgumentList.Arguments[0].Expression, out string modelKey)
            && resolver.TryReadPose3Or6(call.ArgumentList.Arguments, 1, out PoseDegreesModel pose))
        {
            node.Props.Add(new JunctionStaticPropPlacement(modelKey, pose));
            return true;
        }

        return false;
    }

    public static bool TryParseSkipRule(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out SplineSkipRule? skip)
    {
        skip = null;
        if (args.Count == 1 && resolver.TryGetString(args[0].Expression, out string keyOnly))
        {
            skip = new SplineSkipRule(keyOnly, null, null);
            return true;
        }

        if (args.Count == 3
            && resolver.TryGetString(args[0].Expression, out string key)
            && resolver.TryGetAnchoredDistance(args[1].Expression, anchorAliases, out AnchoredDistance from, out bool fromMax)
            && !fromMax
            && resolver.TryGetAnchoredDistance(args[2].Expression, anchorAliases, out AnchoredDistance to, out _))
        {
            skip = new SplineSkipRule(key, from, to);
            return true;
        }

        return false;
    }

    public static bool TryApplySplineCurveCalls(
        IReadOnlyList<InvocationExpressionSyntax> calls,
        ICsxValueResolver resolver,
        SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineCurveKind(method, out SplineCurveSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineCurveSegmentKind.Straight && (args.Count == 1 || args.Count == 2)
                && resolver.TryGetDouble(args[0].Expression, out double len))
            {
                string? anchor = null;
                if (args.Count == 2 && !resolver.TryReadOutAnchor(args[1], out anchor))
                {
                    return false;
                }

                node.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, len, anchor));
                continue;
            }

            if ((kind == SplineCurveSegmentKind.ByRadius || kind == SplineCurveSegmentKind.ByCurvature)
                && (args.Count == 2 || args.Count == 3)
                && resolver.TryGetDouble(args[0].Expression, out double val)
                && resolver.TryGetDouble(args[1].Expression, out double arcLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !resolver.TryReadOutAnchor(args[2], out anchor))
                {
                    return false;
                }

                node.Curves.Add(new SplineCurveSegment(kind, val, arcLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }

    public static bool TryApplySplineGradientCalls(
        IReadOnlyList<InvocationExpressionSyntax> calls,
        ICsxValueResolver resolver,
        SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineGradientKind(method, out SplineGradientSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineGradientSegmentKind.Constant && (args.Count == 1 || args.Count == 2)
                && resolver.TryGetDouble(args[0].Expression, out double cLen))
            {
                string? anchor = null;
                if (args.Count == 2 && !resolver.TryReadOutAnchor(args[1], out anchor))
                {
                    return false;
                }

                node.Gradients.Add(new SplineGradientSegment(SplineGradientSegmentKind.Constant, 0.0, cLen, anchor));
                continue;
            }

            if (kind != SplineGradientSegmentKind.Constant && (args.Count == 2 || args.Count == 3)
                && resolver.TryGetDouble(args[0].Expression, out double delta)
                && resolver.TryGetDouble(args[1].Expression, out double tLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !resolver.TryReadOutAnchor(args[2], out anchor))
                {
                    return false;
                }

                node.Gradients.Add(new SplineGradientSegment(kind, delta, tLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }

    public static bool TryApplySplineCantCalls(
        IReadOnlyList<InvocationExpressionSyntax> calls,
        ICsxValueResolver resolver,
        SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineCantKind(method, out SplineCantSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineCantSegmentKind.Constant && (args.Count == 1 || args.Count == 2)
                && resolver.TryGetDouble(args[0].Expression, out double cLen))
            {
                string? anchor = null;
                if (args.Count == 2 && !resolver.TryReadOutAnchor(args[1], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(SplineCantSegmentKind.Constant, 0.0, 0.0, cLen, anchor));
                continue;
            }

            if (kind == SplineCantSegmentKind.TransitionToHeight && (args.Count == 3 || args.Count == 4)
                && resolver.TryGetDouble(args[0].Expression, out double height)
                && resolver.TryGetDouble(args[1].Expression, out double gauge)
                && resolver.TryGetDouble(args[2].Expression, out double hLen))
            {
                string? anchor = null;
                if (args.Count == 4 && !resolver.TryReadOutAnchor(args[3], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(SplineCantSegmentKind.TransitionToHeight, height, gauge, hLen, anchor));
                continue;
            }

            if (kind != SplineCantSegmentKind.Constant && kind != SplineCantSegmentKind.TransitionToHeight
                && (args.Count == 2 || args.Count == 3)
                && resolver.TryGetDouble(args[0].Expression, out double target)
                && resolver.TryGetDouble(args[1].Expression, out double tLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !resolver.TryReadOutAnchor(args[2], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(kind, target, 0.0, tLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }
}
