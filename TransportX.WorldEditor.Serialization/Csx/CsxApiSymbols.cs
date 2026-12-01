using System;
using System.Collections.Generic;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;
using ScriptingCommands = TransportX.Scripting.Worlds.Commands;
using ScriptingExtensions = TransportX.Scripting.Worlds.Commands.Extensions;
using TransportJunction = TransportX.Extensions.Network.Elements.Junction;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Centralized <c>nameof(...)</c>-backed TransportX scripting API symbol table and
/// bidirectional enum-to-method-name mappings used across serializers, highlighters,
/// storage classification, sidecar generation, and importers.
/// </summary>
public static class CsxApiSymbols
{
    // Commander global properties & methods
    public const string World = nameof(ScriptingCommands.Commander.World);
    public const string Avatar = nameof(ScriptingCommands.Commander.Avatar);
    public const string Background = nameof(ScriptingCommands.Commander.Background);
    public const string Camera = nameof(ScriptingCommands.Commander.Camera);
    public const string Chunks = nameof(ScriptingCommands.Commander.Chunks);
    public const string Components = nameof(ScriptingCommands.Commander.Components);
    public const string CrossSections = nameof(ScriptingCommands.Commander.CrossSections);
    public const string Debug = nameof(ScriptingCommands.Commander.Debug);
    public const string DirectionalLight = nameof(ScriptingCommands.Commander.DirectionalLight);
    public const string Environment = nameof(ScriptingCommands.Commander.Environment);
    public const string Input = nameof(ScriptingCommands.Commander.Input);
    public const string Models = nameof(ScriptingCommands.Commander.Models);
    public const string Network = nameof(ScriptingCommands.Commander.Network);
    public const string Signals = nameof(ScriptingCommands.Commander.Signals);
    public const string Sounds = nameof(ScriptingCommands.Commander.Sounds);
    public const string Triggers = nameof(ScriptingCommands.Commander.Triggers);
    public const string Component = nameof(ScriptingCommands.Commander.Component);

    // Canonical local variable names emitted by editor serializers
    public const string SplineTemplateVar = "tSpline";
    public const string JunctionTemplateVar = "tJunction";
    public const string SplineFactoryVar = "fSpline";
    public const string JunctionFactoryVar = "fJunction";
    public const string PathVarPrefix = "tPath";
    public const string CurveVarPrefix = "tCurve";

    // Network member names and qualified receiver paths
    public const string LaneTraffic = nameof(ScriptingCommands.Network.LaneTraffic);
    public const string LaneLayouts = nameof(ScriptingCommands.Network.LaneLayouts);
    public const string Templates = nameof(ScriptingCommands.Network.Templates);
    public const string Splines = nameof(ScriptingCommands.Network.Splines);
    public const string Junctions = nameof(ScriptingCommands.Network.Junctions);

    public const string NetworkLaneTrafficPath = $"{Network}.{LaneTraffic}";
    public const string NetworkLaneLayoutsPath = $"{Network}.{LaneLayouts}";
    public const string NetworkTemplatesPath = $"{Network}.{Templates}";
    public const string NetworkSplinesPath = $"{Network}.{Splines}";
    public const string NetworkJunctionsPath = $"{Network}.{Junctions}";

    // Init & resource loading methods
    public const string LoadList = nameof(ScriptingCommands.Models.LoadList);
    public const string Load = nameof(ScriptingCommands.CrossSections.Load);
    public const string AddType = nameof(ScriptingCommands.LaneTraffic.AddType);
    public const string AddGroup = nameof(ScriptingCommands.LaneTraffic.AddGroup);
    public const string AddOpposition = nameof(ScriptingCommands.LaneLayouts.AddOpposition);
    public const string CreateSpline = nameof(ScriptingCommands.NetworkTemplates.CreateSpline);
    public const string CreateJunction = nameof(ScriptingCommands.NetworkTemplates.CreateJunction);

    // World environment, camera, avatar, lighting, and background methods
    public const string Locate = nameof(ScriptingCommands.Camera.Locate);
    public const string SetDefault = nameof(ScriptingCommands.WorldEnvironment.SetDefault);
    public const string SetColor = nameof(ScriptingCommands.DirectionalLight.SetColor);
    public const string SetDirection = nameof(ScriptingCommands.DirectionalLight.SetDirection);
    public const string SetIntensity = nameof(ScriptingCommands.DirectionalLight.SetIntensity);
    public const string Add = nameof(ScriptingCommands.Background.Add);

    // Chunk & network placement / topology members
    public const string PutProp = nameof(ScriptingCommands.ChunkCommand.PutProp);
    public const string PutExtrusion = nameof(ScriptingCommands.SplineFactoryCommand.PutExtrusion);
    public const string BeginSpline = nameof(ScriptingCommands.ChunkCommand.BeginSpline);
    public const string PutJunction = nameof(ScriptingCommands.ChunkCommand.PutJunction);
    public const string IntoSpline = nameof(ScriptingCommands.SplineCommand.IntoSpline);
    public const string IntoJunction = nameof(ScriptingCommands.SplineCommand.IntoJunction);
    public const string Connect = nameof(ScriptingCommands.Network.Connect);
    public const string ConnectBezier = nameof(ScriptingCommands.SplineFactoryCommand.ConnectBezier);
    public const string Build = nameof(ScriptingCommands.SplineFactoryCommand.Build);
    public const string Key = nameof(ScriptingCommands.SplineFactoryCommand.Key);
    public const string Inlet = nameof(ScriptingCommands.SplineCommand.Inlet);
    public const string Outlet = nameof(ScriptingCommands.SplineCommand.Outlet);
    public const string Junction = nameof(ScriptingCommands.JunctionCommand.Junction);
    public const string Ports = nameof(TransportJunction.Ports);
    public const string Paths = nameof(ScriptingCommands.JunctionFactoryCommand.Paths);
    public const string Curves = nameof(ScriptingCommands.SplineFactoryCommand.Curves);
    public const string Gradients = nameof(ScriptingCommands.SplineFactoryCommand.Gradients);
    public const string Cants = nameof(ScriptingCommands.SplineFactoryCommand.Cants);
    public const string SkipProp = nameof(ScriptingCommands.SplineFactoryCommand.SkipProp);
    public const string SkipExtrusion = nameof(ScriptingCommands.SplineFactoryCommand.SkipExtrusion);

    // Spline segment method names
    public const string CurveStraight = nameof(ScriptingCommands.SplineFactoryCommand.CurveList.Straight);
    public const string CurveByRadius = nameof(ScriptingCommands.SplineFactoryCommand.CurveList.ByRadius);
    public const string CurveByCurvature = nameof(ScriptingCommands.SplineFactoryCommand.CurveList.ByCurvature);

    public const string SegmentConstant = nameof(ScriptingCommands.SplineFactoryCommand.GradientList.Constant);
    public const string GradientTransitionByRadian = nameof(ScriptingCommands.SplineFactoryCommand.GradientList.TransitionByRadian);
    public const string GradientTransitionByDegree = nameof(ScriptingCommands.SplineFactoryCommand.GradientList.TransitionByDegree);
    public const string GradientTransitionByPercent = nameof(ScriptingCommands.SplineFactoryCommand.GradientList.TransitionByPercent);
    public const string GradientTransitionByPermil = nameof(ScriptingCommands.SplineFactoryCommand.GradientList.TransitionByPermil);

    public const string CantTransitionToRadian = nameof(ScriptingCommands.SplineFactoryCommand.CantList.TransitionToRadian);
    public const string CantTransitionToDegree = nameof(ScriptingCommands.SplineFactoryCommand.CantList.TransitionToDegree);
    public const string CantTransitionToPercent = nameof(ScriptingCommands.SplineFactoryCommand.CantList.TransitionToPercent);
    public const string CantTransitionToHeight = nameof(ScriptingCommands.SplineFactoryCommand.CantList.TransitionToHeight);

    // Junction template / path / curve / width members
    public const string AddPort = nameof(ScriptingCommands.JunctionTemplate.AddPort);
    public const string AddRelay = nameof(ScriptingCommands.JunctionTemplate.AddRelay);
    public const string Wire = nameof(ScriptingCommands.JunctionTemplate.Wire);
    public const string AddCurve = nameof(ScriptingCommands.JunctionTemplate.AddCurve);
    public const string AllowTraffic = nameof(ScriptingCommands.JunctionPathTemplate.AllowTraffic);
    public const string TrafficDensity = nameof(ScriptingExtensions.JunctionPathTemplateExtensions.TrafficDensity);
    public const string Width = nameof(ScriptingCommands.JunctionPathTemplate.Width);
    public const string WidthTransitionTo = nameof(ScriptingCommands.JunctionPathTemplate.WidthPointList.TransitionTo);
    public const string StraightTo = nameof(ScriptingCommands.JunctionPathTemplate.StraightTo);
    public const string BezierTo = nameof(ScriptingCommands.JunctionPathTemplate.BezierTo);
    public const string StraightToEnd = nameof(ScriptingCommands.JunctionPathTemplate.StraightToEnd);
    public const string BezierToEnd = nameof(ScriptingCommands.JunctionPathTemplate.BezierToEnd);

    // Qualified call signatures used for script role detection
    public const string ModelsLoadListCall = $"{Models}.{LoadList}";
    public const string CrossSectionsLoadListCall = $"{CrossSections}.{LoadList}";
    public const string NetworkLaneLayoutsLoadCall = $"{NetworkLaneLayoutsPath}.{Load}";
    public const string NetworkTemplatesCreateSplineCall = $"{NetworkTemplatesPath}.{CreateSpline}";
    public const string NetworkTemplatesCreateJunctionCall = $"{NetworkTemplatesPath}.{CreateJunction}";

    /// <summary>
    /// Known script global identifiers and canonical editor variable names for syntax highlighting.
    /// </summary>
    public static readonly IReadOnlySet<string> HighlightScriptGlobals = new HashSet<string>(StringComparer.Ordinal)
    {
        World,
        Chunks,
        Network,
        Component,
        Components,
        Models,
        Sounds,
        CrossSections,
        Camera,
        Avatar,
        Environment,
        DirectionalLight,
        Background,
        Input,
        Signals,
        Triggers,
        Debug,
        SplineTemplateVar,
        JunctionTemplateVar,
        SplineFactoryVar,
        JunctionFactoryVar,
        "spline",
        "junction",
    };

    public static string GetMethodName(SplineCurveSegmentKind kind)
    {
        return kind switch
        {
            SplineCurveSegmentKind.Straight => CurveStraight,
            SplineCurveSegmentKind.ByRadius => CurveByRadius,
            SplineCurveSegmentKind.ByCurvature => CurveByCurvature,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応の平面曲線セグメント種別です。"),
        };
    }

    public static bool TryParseSplineCurveKind(string methodName, out SplineCurveSegmentKind kind)
    {
        switch (methodName)
        {
            case CurveStraight:
                kind = SplineCurveSegmentKind.Straight;
                return true;
            case CurveByRadius:
                kind = SplineCurveSegmentKind.ByRadius;
                return true;
            case CurveByCurvature:
                kind = SplineCurveSegmentKind.ByCurvature;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static string GetMethodName(SplineGradientSegmentKind kind)
    {
        return kind switch
        {
            SplineGradientSegmentKind.Constant => SegmentConstant,
            SplineGradientSegmentKind.TransitionByRadian => GradientTransitionByRadian,
            SplineGradientSegmentKind.TransitionByDegree => GradientTransitionByDegree,
            SplineGradientSegmentKind.TransitionByPercent => GradientTransitionByPercent,
            SplineGradientSegmentKind.TransitionByPermil => GradientTransitionByPermil,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応の縦断曲線セグメント種別です。"),
        };
    }

    public static bool TryParseSplineGradientKind(string methodName, out SplineGradientSegmentKind kind)
    {
        switch (methodName)
        {
            case SegmentConstant:
                kind = SplineGradientSegmentKind.Constant;
                return true;
            case GradientTransitionByRadian:
                kind = SplineGradientSegmentKind.TransitionByRadian;
                return true;
            case GradientTransitionByDegree:
                kind = SplineGradientSegmentKind.TransitionByDegree;
                return true;
            case GradientTransitionByPercent:
                kind = SplineGradientSegmentKind.TransitionByPercent;
                return true;
            case GradientTransitionByPermil:
                kind = SplineGradientSegmentKind.TransitionByPermil;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static string GetMethodName(SplineCantSegmentKind kind)
    {
        return kind switch
        {
            SplineCantSegmentKind.Constant => SegmentConstant,
            SplineCantSegmentKind.TransitionToRadian => CantTransitionToRadian,
            SplineCantSegmentKind.TransitionToDegree => CantTransitionToDegree,
            SplineCantSegmentKind.TransitionToPercent => CantTransitionToPercent,
            SplineCantSegmentKind.TransitionToHeight => CantTransitionToHeight,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応のカントセグメント種別です。"),
        };
    }

    public static bool TryParseSplineCantKind(string methodName, out SplineCantSegmentKind kind)
    {
        switch (methodName)
        {
            case SegmentConstant:
                kind = SplineCantSegmentKind.Constant;
                return true;
            case CantTransitionToRadian:
                kind = SplineCantSegmentKind.TransitionToRadian;
                return true;
            case CantTransitionToDegree:
                kind = SplineCantSegmentKind.TransitionToDegree;
                return true;
            case CantTransitionToPercent:
                kind = SplineCantSegmentKind.TransitionToPercent;
                return true;
            case CantTransitionToHeight:
                kind = SplineCantSegmentKind.TransitionToHeight;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static string GetMethodName(JunctionCurveSegmentKind kind)
    {
        return kind switch
        {
            JunctionCurveSegmentKind.StraightTo => StraightTo,
            JunctionCurveSegmentKind.BezierTo => BezierTo,
            JunctionCurveSegmentKind.StraightToEnd => StraightToEnd,
            JunctionCurveSegmentKind.BezierToEnd => BezierToEnd,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応のジャンクション曲線セグメント種別です。"),
        };
    }

    public static bool TryParseJunctionCurveKind(string methodName, out JunctionCurveSegmentKind kind)
    {
        switch (methodName)
        {
            case StraightTo:
                kind = JunctionCurveSegmentKind.StraightTo;
                return true;
            case BezierTo:
                kind = JunctionCurveSegmentKind.BezierTo;
                return true;
            case StraightToEnd:
                kind = JunctionCurveSegmentKind.StraightToEnd;
                return true;
            case BezierToEnd:
                kind = JunctionCurveSegmentKind.BezierToEnd;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    public static string GetMethodName(JunctionWidthSegmentKind kind)
    {
        return kind switch
        {
            JunctionWidthSegmentKind.Constant => SegmentConstant,
            JunctionWidthSegmentKind.TransitionTo => WidthTransitionTo,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未対応の幅員セグメント種別です。"),
        };
    }

    public static bool TryParseJunctionWidthKind(string methodName, out JunctionWidthSegmentKind kind)
    {
        switch (methodName)
        {
            case SegmentConstant:
                kind = JunctionWidthSegmentKind.Constant;
                return true;
            case WidthTransitionTo:
                kind = JunctionWidthSegmentKind.TransitionTo;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
