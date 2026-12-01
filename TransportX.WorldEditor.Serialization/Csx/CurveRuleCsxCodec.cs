using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Shared AST parser and canonical code formatter for <c>PutProp</c>, <c>PutExtrusion</c>,
/// <c>StraightTo</c>/<c>BezierTo</c> segments, width segments, and spline/junction template calls
/// shared across canonical serializers and <see cref="Import.CsxScriptImportEngine"/> via
/// <see cref="ICsxValueResolver"/>.
/// </summary>
internal static class CurveRuleCsxCodec
{
    public static bool TryParsePropBody(
        SeparatedSyntaxList<ArgumentSyntax> args,
        int startIdx,
        out List<string> modelKeys,
        out PoseDegreesModel pose,
        out AnchoredDistance from,
        out double span,
        out double interval,
        out int count)
    {
        return TryParsePropBody(
            args,
            startIdx,
            LiteralCsxValueResolver.Instance,
            anchorAliases: null,
            out modelKeys,
            out pose,
            out from,
            out span,
            out interval,
            out count);
    }

    public static bool TryParsePropBody(
        SeparatedSyntaxList<ArgumentSyntax> args,
        int startIdx,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out List<string> modelKeys,
        out PoseDegreesModel pose,
        out AnchoredDistance from,
        out double span,
        out double interval,
        out int count)
    {
        modelKeys = new List<string>();
        pose = PoseDegreesModel.Identity;
        from = AnchoredDistance.Zero;
        span = 0.0;
        interval = 1.0;
        count = int.MaxValue;

        if (args.Count <= startIdx || !resolver.TryGetStringList(args[startIdx].Expression, out modelKeys))
        {
            return false;
        }

        int idx = startIdx + 1;
        int rem = args.Count - idx;
        bool hasRot;
        bool hasCount;

        if (rem == 6)
        {
            hasRot = false;
            hasCount = false;
        }
        else if (rem == 7)
        {
            hasRot = false;
            hasCount = true;
        }
        else if (rem == 9)
        {
            hasRot = true;
            hasCount = false;
        }
        else if (rem == 10)
        {
            hasRot = true;
            hasCount = true;
        }
        else
        {
            return false;
        }

        if (!resolver.TryGetDouble(args[idx++].Expression, out double x)
            || !resolver.TryGetDouble(args[idx++].Expression, out double y)
            || !resolver.TryGetDouble(args[idx++].Expression, out double z))
        {
            return false;
        }

        double rx = 0.0;
        double ry = 0.0;
        double rz = 0.0;
        if (hasRot)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out rx)
                || !resolver.TryGetDouble(args[idx++].Expression, out ry)
                || !resolver.TryGetDouble(args[idx++].Expression, out rz))
            {
                return false;
            }
        }

        if (!resolver.TryGetAnchoredDistance(args[idx++].Expression, anchorAliases, out from, out bool isMax) || isMax)
        {
            return false;
        }

        if (!resolver.TryGetDouble(args[idx++].Expression, out span)
            || !resolver.TryGetDouble(args[idx++].Expression, out interval))
        {
            return false;
        }

        if (hasCount && !resolver.TryGetInt(args[idx].Expression, out count))
        {
            return false;
        }

        pose = new PoseDegreesModel(x, y, z, rx, ry, rz);
        return true;
    }

    public static bool TryParseCurveProp(SeparatedSyntaxList<ArgumentSyntax> args, out CurvePropPlacementRule? rule)
    {
        return TryParseCurveProp(args, LiteralCsxValueResolver.Instance, anchorAliases: null, out rule);
    }

    public static bool TryParseCurveProp(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out CurvePropPlacementRule? rule)
    {
        rule = null;
        if (!TryParsePropBody(
            args,
            0,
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

        rule = new CurvePropPlacementRule
        {
            Pose = pose,
            From = from,
            Span = span,
            Interval = interval,
            Count = count,
        };
        rule.ModelKeys.AddRange(models);
        return true;
    }

    public static bool TryParseCurveExtrusion(
        SeparatedSyntaxList<ArgumentSyntax> args,
        out CurveExtrusionPlacementRule? rule)
    {
        return TryParseCurveExtrusion(args, LiteralCsxValueResolver.Instance, anchorAliases: null, out rule);
    }

    public static bool TryParseCurveExtrusion(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out CurveExtrusionPlacementRule? rule)
    {
        rule = null;
        if (args.Count < 5)
        {
            return false;
        }

        string? key = null;
        int idx = 0;

        if (resolver.TryGetNullableString(args[0].Expression, out string? maybeKey)
            && resolver.TryGetString(args[1].Expression, out _))
        {
            key = maybeKey;
            idx = 1;
        }

        if (!resolver.TryGetString(args[idx].Expression, out string csKey))
        {
            return false;
        }

        idx++;
        int rem = args.Count - idx;

        double offsetX = 0.0;
        double offsetY = 0.0;
        double baseInterval;
        double maxDeviation;
        double maxAngleDelta;
        double vScale = 1.0;
        double vOffset = 0.0;
        AnchoredDistance from;
        AnchoredDistance? to = null;

        bool hasXY = rem == 6 || rem == 7 || rem == 8 || rem == 9;
        bool hasUV = rem == 8 || rem == 9;
        bool hasTo = rem == 5 || rem == 7 || rem == 9;

        if (rem < 4 || 9 < rem)
        {
            return false;
        }

        if (hasXY)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out offsetX)
                || !resolver.TryGetDouble(args[idx++].Expression, out offsetY))
            {
                return false;
            }
        }

        if (!resolver.TryGetDouble(args[idx++].Expression, out baseInterval)
            || !resolver.TryGetDouble(args[idx++].Expression, out maxDeviation)
            || !resolver.TryGetDouble(args[idx++].Expression, out maxAngleDelta))
        {
            return false;
        }

        if (hasUV)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out vScale)
                || !resolver.TryGetDouble(args[idx++].Expression, out vOffset))
            {
                return false;
            }
        }

        if (!resolver.TryGetAnchoredDistance(args[idx++].Expression, anchorAliases, out from, out bool fromMax) || fromMax)
        {
            return false;
        }

        if (hasTo)
        {
            if (!resolver.TryGetAnchoredDistance(args[idx].Expression, anchorAliases, out AnchoredDistance toVal, out bool toIsMax))
            {
                return false;
            }

            to = toIsMax ? null : toVal;
        }

        rule = new CurveExtrusionPlacementRule
        {
            Key = key,
            CrossSectionKey = csKey,
            OffsetX = offsetX,
            OffsetY = offsetY,
            BaseInterval = baseInterval,
            MaxDeviation = maxDeviation,
            MaxAngleDeltaDeg = maxAngleDelta,
            VIntervalScale = vScale,
            VOffset = vOffset,
            From = from,
            To = to,
        };
        return true;
    }

    public static bool TryParseSplineTemplateProp(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        out SplineTemplatePropRule? rule)
    {
        rule = null;
        if (args.Count < 7)
        {
            return false;
        }

        string? key = null;
        int idx = 0;

        if (resolver.TryGetNullableString(args[0].Expression, out string? maybeKey)
            && resolver.TryGetStringList(args[1].Expression, out _))
        {
            key = maybeKey;
            idx = 1;
        }

        if (!resolver.TryGetStringList(args[idx].Expression, out List<string> models))
        {
            return false;
        }

        idx++;
        int rem = args.Count - idx;
        if (rem != 6 && rem != 9)
        {
            return false;
        }

        if (!resolver.TryGetDouble(args[idx++].Expression, out double x)
            || !resolver.TryGetDouble(args[idx++].Expression, out double y)
            || !resolver.TryGetDouble(args[idx++].Expression, out double z))
        {
            return false;
        }

        double rx = 0.0;
        double ry = 0.0;
        double rz = 0.0;
        if (rem == 9)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out rx)
                || !resolver.TryGetDouble(args[idx++].Expression, out ry)
                || !resolver.TryGetDouble(args[idx++].Expression, out rz))
            {
                return false;
            }
        }

        if (!resolver.TryGetDouble(args[idx++].Expression, out double from)
            || !resolver.TryGetDouble(args[idx++].Expression, out double span)
            || !resolver.TryGetDouble(args[idx].Expression, out double interval))
        {
            return false;
        }

        rule = new SplineTemplatePropRule
        {
            Key = key,
            Pose = new PoseDegreesModel(x, y, z, rx, ry, rz),
            From = from,
            Span = span,
            Interval = interval,
        };
        rule.ModelKeys.AddRange(models);
        return true;
    }

    public static bool TryParseSplineTemplateExtrusion(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        out SplineTemplateExtrusionRule? rule)
    {
        rule = null;
        if (args.Count < 5)
        {
            return false;
        }

        string? key = null;
        int idx = 0;

        if (resolver.TryGetNullableString(args[0].Expression, out string? maybeKey)
            && resolver.TryGetString(args[1].Expression, out _))
        {
            key = maybeKey;
            idx = 1;
        }

        if (!resolver.TryGetString(args[idx].Expression, out string csKey))
        {
            return false;
        }

        idx++;
        int rem = args.Count - idx;
        double offsetX = 0.0;
        double offsetY = 0.0;
        double baseInterval;
        double maxDev;
        double maxAngle;
        double vScale = 1.0;
        double vOffset = 0.0;
        double from;

        if (rem == 4)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out baseInterval)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxDev)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxAngle)
                || !resolver.TryGetDouble(args[idx].Expression, out from))
            {
                return false;
            }
        }
        else if (rem == 6)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out offsetX)
                || !resolver.TryGetDouble(args[idx++].Expression, out offsetY)
                || !resolver.TryGetDouble(args[idx++].Expression, out baseInterval)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxDev)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxAngle)
                || !resolver.TryGetDouble(args[idx].Expression, out from))
            {
                return false;
            }
        }
        else if (rem == 8)
        {
            if (!resolver.TryGetDouble(args[idx++].Expression, out offsetX)
                || !resolver.TryGetDouble(args[idx++].Expression, out offsetY)
                || !resolver.TryGetDouble(args[idx++].Expression, out baseInterval)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxDev)
                || !resolver.TryGetDouble(args[idx++].Expression, out maxAngle)
                || !resolver.TryGetDouble(args[idx++].Expression, out vScale)
                || !resolver.TryGetDouble(args[idx++].Expression, out vOffset)
                || !resolver.TryGetDouble(args[idx].Expression, out from))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        rule = new SplineTemplateExtrusionRule
        {
            Key = key,
            CrossSectionKey = csKey,
            OffsetX = offsetX,
            OffsetY = offsetY,
            BaseInterval = baseInterval,
            MaxDeviation = maxDev,
            MaxAngleDeltaDeg = maxAngle,
            VIntervalScale = vScale,
            VOffset = vOffset,
            From = from,
        };
        return true;
    }

    public static bool TryParseJunctionTemplateCall(
        InvocationExpressionSyntax call,
        ICsxValueResolver resolver,
        JunctionTemplateDocument doc)
    {
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.AddPort && args.Count == 8
            && resolver.TryGetString(args[0].Expression, out string portKey)
            && resolver.TryGetString(args[1].Expression, out string portLayout)
            && resolver.TryReadPose6(args, 2, out PoseDegreesModel portPose))
        {
            doc.Ports.Add(new JunctionPortDefinition(portKey, portLayout, portPose));
            return true;
        }

        if (method == CsxApiSymbols.AddRelay && args.Count == 9
            && resolver.TryGetString(args[0].Expression, out string inKey)
            && resolver.TryGetString(args[1].Expression, out string outKey)
            && resolver.TryGetString(args[2].Expression, out string relayLayout)
            && resolver.TryReadPose6(args, 3, out PoseDegreesModel relayPose))
        {
            doc.Relays.Add(new JunctionRelayDefinition(inKey, outKey, relayLayout, relayPose));
            return true;
        }

        if (method == CsxApiSymbols.PutProp && (args.Count == 4 || args.Count == 7)
            && resolver.TryGetString(args[0].Expression, out string modelKey)
            && resolver.TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
        {
            doc.Props.Add(new JunctionStaticPropPlacement(modelKey, pose));
            return true;
        }

        return false;
    }

    public static bool TryParseJunctionAddCurveOrigin(
        SeparatedSyntaxList<ArgumentSyntax> args,
        ICsxValueResolver resolver,
        out string key,
        out JunctionCurveOriginModel? origin)
    {
        key = string.Empty;
        origin = null;

        if (args.Count == 7
            && resolver.TryGetString(args[0].Expression, out key)
            && resolver.TryReadPose6(args, 1, out PoseDegreesModel absPose))
        {
            origin = JunctionCurveOriginModel.Absolute(absPose);
            return true;
        }

        if ((args.Count == 3 || args.Count == 9)
            && resolver.TryGetString(args[0].Expression, out key)
            && resolver.TryGetString(args[1].Expression, out string portKey)
            && resolver.TryGetInt(args[2].Expression, out int pinIndex))
        {
            if (args.Count == 3)
            {
                origin = JunctionCurveOriginModel.FromPortPin(portKey, pinIndex);
                return true;
            }

            if (resolver.TryReadPose6(args, 3, out PoseDegreesModel relOffset))
            {
                origin = JunctionCurveOriginModel.FromPortPinWithOffset(portKey, pinIndex, relOffset);
                return true;
            }
        }

        return false;
    }

    public static bool TryParseJunctionWidthSegment(
        InvocationExpressionSyntax call,
        ICsxValueResolver resolver,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out JunctionWidthSegment? segment)
    {
        segment = null;
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        if (method is null || !CsxApiSymbols.TryParseJunctionWidthKind(method, out JunctionWidthSegmentKind kind))
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (kind == JunctionWidthSegmentKind.Constant && (args.Count == 1 || args.Count == 2))
        {
            if (!resolver.TryGetAnchoredDistance(args[0].Expression, anchorAliases, out AnchoredDistance length, out bool isMax) || isMax)
            {
                return false;
            }

            string? anchor = null;
            if (args.Count == 2 && !resolver.TryReadOutAnchor(args[1], out anchor))
            {
                return false;
            }

            segment = new JunctionWidthSegment(JunctionWidthSegmentKind.Constant, 0.0, 0.0, length, anchor);
            return true;
        }

        if (kind == JunctionWidthSegmentKind.TransitionTo && (args.Count == 3 || args.Count == 4))
        {
            if (!resolver.TryGetDouble(args[0].Expression, out double left)
                || !resolver.TryGetDouble(args[1].Expression, out double right)
                || !resolver.TryGetAnchoredDistance(args[2].Expression, anchorAliases, out AnchoredDistance length, out bool isMax)
                || isMax)
            {
                return false;
            }

            string? anchor = null;
            if (args.Count == 4 && !resolver.TryReadOutAnchor(args[3], out anchor))
            {
                return false;
            }

            segment = new JunctionWidthSegment(JunctionWidthSegmentKind.TransitionTo, left, right, length, anchor);
            return true;
        }

        return false;
    }

    public static string FormatCurveProp(string indent, string targetExpr, CurvePropPlacementRule prop)
    {
        string countArg = prop.Count < int.MaxValue
            ? $", {CsxCodeWriter.FormatInt(prop.Count)}"
            : string.Empty;
        return $"{indent}{targetExpr}.{CsxApiSymbols.PutProp}({CsxCodeWriter.FormatStringArray(prop.ModelKeys)}, "
            + $"{CsxCodeWriter.FormatPoseArgs(prop.Pose)}, "
            + $"{DistanceExprCodec.Format(prop.From)}, "
            + $"{CsxCodeWriter.FormatNumber(prop.Span)}, "
            + $"{CsxCodeWriter.FormatNumber(prop.Interval)}{countArg});\n";
    }

    public static string FormatCurveExtrusion(string indent, string targetExpr, CurveExtrusionPlacementRule ext)
    {
        string keyPrefix = ext.Key is null ? string.Empty : $"{CsxCodeWriter.FormatString(ext.Key)}, ";
        return $"{indent}{targetExpr}.{CsxApiSymbols.PutExtrusion}({keyPrefix}"
            + $"{CsxCodeWriter.FormatString(ext.CrossSectionKey)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.OffsetX)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.OffsetY)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.BaseInterval)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.MaxDeviation)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.MaxAngleDeltaDeg)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.VIntervalScale)}, "
            + $"{CsxCodeWriter.FormatNumber(ext.VOffset)}, "
            + $"{DistanceExprCodec.Format(ext.From)}, "
            + $"{DistanceExprCodec.FormatNullableUpperBound(ext.To)});\n";
    }

    public static bool TryParseJunctionCurveSegment(
        InvocationExpressionSyntax call,
        bool allowToEnd,
        out JunctionCurveSegment? segment)
    {
        return TryParseJunctionCurveSegment(call, allowToEnd, LiteralCsxValueResolver.Instance, out segment);
    }

    public static bool TryParseJunctionCurveSegment(
        InvocationExpressionSyntax call,
        bool allowToEnd,
        ICsxValueResolver resolver,
        out JunctionCurveSegment? segment)
    {
        segment = null;
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        if (method is null || !CsxApiSymbols.TryParseJunctionCurveKind(method, out JunctionCurveSegmentKind kind))
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (kind == JunctionCurveSegmentKind.StraightTo)
        {
            if (args.Count != 6 && args.Count != 7)
            {
                return false;
            }

            if (!resolver.TryReadPose6(args, 0, out PoseDegreesModel pose))
            {
                return false;
            }

            string? anchorId = null;
            if (args.Count == 7 && !resolver.TryReadOutAnchor(args[6], out anchorId))
            {
                return false;
            }

            segment = new JunctionCurveSegment(JunctionCurveSegmentKind.StraightTo, pose, 0.5, anchorId);
            return true;
        }

        if (kind == JunctionCurveSegmentKind.BezierTo)
        {
            if (args.Count < 6 || 8 < args.Count)
            {
                return false;
            }

            if (!resolver.TryReadPose6(args, 0, out PoseDegreesModel pose))
            {
                return false;
            }

            string? anchorId = null;
            double handleScale = 0.5;

            if (args.Count == 7)
            {
                if (resolver.TryReadOutAnchor(args[6], out anchorId))
                {
                }
                else if (!resolver.TryGetDouble(args[6].Expression, out handleScale))
                {
                    return false;
                }
            }
            else if (args.Count == 8)
            {
                if (!resolver.TryReadOutAnchor(args[6], out anchorId)
                    || !resolver.TryGetDouble(args[7].Expression, out handleScale))
                {
                    return false;
                }
            }

            segment = new JunctionCurveSegment(JunctionCurveSegmentKind.BezierTo, pose, handleScale, anchorId);
            return true;
        }

        if (allowToEnd && kind == JunctionCurveSegmentKind.StraightToEnd)
        {
            string? anchorId = null;
            if (args.Count == 1 && !resolver.TryReadOutAnchor(args[0], out anchorId))
            {
                return false;
            }

            if (1 < args.Count)
            {
                return false;
            }

            segment = new JunctionCurveSegment(JunctionCurveSegmentKind.StraightToEnd, PoseDegreesModel.Identity, 0.5, anchorId);
            return true;
        }

        if (allowToEnd && kind == JunctionCurveSegmentKind.BezierToEnd)
        {
            if (2 < args.Count)
            {
                return false;
            }

            string? anchorId = null;
            double handleScale = 0.5;

            if (args.Count == 1)
            {
                if (resolver.TryReadOutAnchor(args[0], out anchorId))
                {
                }
                else if (!resolver.TryGetDouble(args[0].Expression, out handleScale))
                {
                    return false;
                }
            }
            else if (args.Count == 2)
            {
                if (!resolver.TryReadOutAnchor(args[0], out anchorId)
                    || !resolver.TryGetDouble(args[1].Expression, out handleScale))
                {
                    return false;
                }
            }

            segment = new JunctionCurveSegment(JunctionCurveSegmentKind.BezierToEnd, PoseDegreesModel.Identity, handleScale, anchorId);
            return true;
        }

        return false;
    }

    public static bool TryReadPose6(SeparatedSyntaxList<ArgumentSyntax> args, int startIdx, out PoseDegreesModel pose)
    {
        return LiteralCsxValueResolver.Instance.TryReadPose6(args, startIdx, out pose);
    }
}
