using System;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;

namespace TransportX.WorldEditor.Core.Localization;

/// <summary>
/// Centralizes unified Japanese UI display labels, parameter headings, and explanatory tooltips
/// across TransportX.WorldEditor views, viewmodels, canvases, and controls.
/// </summary>
public static class EditorDisplayLabels
{
    /// <summary>Warning tooltip shown for forced port-to-port connection (<c>Network.Connect</c>).</summary>
    public const string ForceConnectTooltip =
        "既存の 2 端子間をそのまま強制的に連結します。位置や角度が一致しない場合は車両が接続部でテレポートするため、通常は使用せず「補間・接続」または「延長」を使用してください。";

    /// <summary>Tooltip shown for Bezier-interpolated connection (<c>ConnectBezier</c>).</summary>
    public const string BezierConnectTooltip =
        "選択中の終端・端子と別の端子を、位置および接線方向に沿った滑らかな補間曲線（新しいスプライン）で接続します。";

    /// <summary>Tooltip shown for extending a new spline or junction from an existing port (<c>IntoSpline</c> / <c>IntoJunction</c>).</summary>
    public const string ExtendTooltip =
        "既存の終端・端子から新しいスプラインまたはジャンクションを延長配置し、始点と自動接続します。";

    /// <summary>Returns the unified Japanese display label for a <see cref="ModelColliderKind"/>.</summary>
    public static string GetModelColliderLabel(ModelColliderKind kind)
    {
        return kind switch
        {
            ModelColliderKind.NonCollision => "衝突なし",
            ModelColliderKind.BoundingBox => "境界箱",
            ModelColliderKind.ConvexHull => "凸包",
            ModelColliderKind.ClosedModel => "閉メッシュ",
            ModelColliderKind.OpenModel => "開メッシュ",
            ModelColliderKind.Box => "直方体",
            ModelColliderKind.Cylinder => "円柱",
            ModelColliderKind.Sphere => "球",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="TextureSampleModeModel"/>.</summary>
    public static string GetTextureSampleModeLabel(TextureSampleModeModel mode)
    {
        return mode switch
        {
            TextureSampleModeModel.None => "なし",
            TextureSampleModeModel.Texture => "テクスチャ",
            TextureSampleModeModel.Screen => "スクリーン",
            _ => mode.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="LaneFlowDirections"/> value.</summary>
    public static string GetLaneFlowDirectionsLabel(LaneFlowDirections directions)
    {
        return directions switch
        {
            LaneFlowDirections.In => "流入",
            LaneFlowDirections.Out => "流出",
            LaneFlowDirections.InOut => "双方向",
            _ => directions.ToString(),
        };
    }

    /// <summary>Returns the compact directional badge string used in lane-layout canvas rows.</summary>
    public static string GetLaneFlowDirectionBadge(LaneFlowDirections directions)
    {
        return directions switch
        {
            LaneFlowDirections.In => "↑流入",
            LaneFlowDirections.Out => "↓流出",
            LaneFlowDirections.InOut => "↕双方向",
            _ => directions.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="SplineCurveSegmentKind"/>.</summary>
    public static string GetSplineCurveSegmentLabel(SplineCurveSegmentKind kind)
    {
        return kind switch
        {
            SplineCurveSegmentKind.Straight => "直線",
            SplineCurveSegmentKind.ByRadius => "半径指定",
            SplineCurveSegmentKind.ByCurvature => "曲率指定",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="SplineGradientSegmentKind"/>.</summary>
    public static string GetSplineGradientSegmentLabel(SplineGradientSegmentKind kind)
    {
        return kind switch
        {
            SplineGradientSegmentKind.Constant => "一定勾配",
            SplineGradientSegmentKind.TransitionByRadian => "遷移 (rad)",
            SplineGradientSegmentKind.TransitionByDegree => "遷移 (°)",
            SplineGradientSegmentKind.TransitionByPercent => "遷移 (%)",
            SplineGradientSegmentKind.TransitionByPermil => "遷移 (‰)",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="SplineCantSegmentKind"/>.</summary>
    public static string GetSplineCantSegmentLabel(SplineCantSegmentKind kind)
    {
        return kind switch
        {
            SplineCantSegmentKind.Constant => "一定カント",
            SplineCantSegmentKind.TransitionToRadian => "遷移 (rad)",
            SplineCantSegmentKind.TransitionToDegree => "遷移 (°)",
            SplineCantSegmentKind.TransitionToPercent => "遷移 (%)",
            SplineCantSegmentKind.TransitionToHeight => "遷移 (カント高 m)",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="PortTargetKind"/>.</summary>
    public static string GetPortTargetLabel(PortTargetKind kind)
    {
        return kind switch
        {
            PortTargetKind.SplineInlet => "スプライン始点",
            PortTargetKind.SplineOutlet => "スプライン終点",
            PortTargetKind.JunctionPort => "ジャンクション端子",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="JunctionCurveSegmentKind"/>.</summary>
    public static string GetJunctionCurveSegmentLabel(JunctionCurveSegmentKind kind)
    {
        return kind switch
        {
            JunctionCurveSegmentKind.StraightTo => "終点座標へ直線",
            JunctionCurveSegmentKind.BezierTo => "終点座標へ曲線",
            JunctionCurveSegmentKind.StraightToEnd => "接続先へ直線",
            JunctionCurveSegmentKind.BezierToEnd => "接続先へ曲線",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="JunctionWidthSegmentKind"/>.</summary>
    public static string GetJunctionWidthSegmentLabel(JunctionWidthSegmentKind kind)
    {
        return kind switch
        {
            JunctionWidthSegmentKind.Constant => "一定幅",
            JunctionWidthSegmentKind.TransitionTo => "幅員遷移",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the unified Japanese display label for a <see cref="JunctionCurveOriginKind"/>.</summary>
    public static string GetJunctionCurveOriginLabel(JunctionCurveOriginKind kind)
    {
        return kind switch
        {
            JunctionCurveOriginKind.AbsolutePose => "テンプレート座標",
            JunctionCurveOriginKind.PortPinRelative => "端子・ピン相対",
            _ => kind.ToString(),
        };
    }

    /// <summary>Returns the compact Japanese track label for track index <c>0..6</c> on the spline editor timeline.</summary>
    public static string GetSplineTrackLabel(int row)
    {
        return row switch
        {
            0 => "平面曲線",
            1 => "縦断曲線",
            2 => "カント",
            3 => "プロップ",
            4 => "プロップスキップ",
            5 => "押し出し",
            6 => "押し出しスキップ",
            _ => string.Empty,
        };
    }

    /// <summary>Returns the input label for the value parameter of a <see cref="SplineCurveSegmentKind"/>.</summary>
    public static string GetSplineCurveValueLabel(SplineCurveSegmentKind kind)
    {
        return kind == SplineCurveSegmentKind.ByCurvature
            ? "曲率 κ (1/m)"
            : "半径 R (m)";
    }

    /// <summary>Returns the input label for the delta parameter of a <see cref="SplineGradientSegmentKind"/>.</summary>
    public static string GetSplineGradientDeltaLabel(SplineGradientSegmentKind kind)
    {
        return kind switch
        {
            SplineGradientSegmentKind.TransitionByRadian => "変化量 (rad)",
            SplineGradientSegmentKind.TransitionByDegree => "変化量 (°)",
            SplineGradientSegmentKind.TransitionByPercent => "変化量 (%)",
            SplineGradientSegmentKind.TransitionByPermil => "変化量 (‰)",
            _ => "変化量",
        };
    }

    /// <summary>Returns the input label for the target parameter of a <see cref="SplineCantSegmentKind"/>.</summary>
    public static string GetSplineCantTargetLabel(SplineCantSegmentKind kind)
    {
        return kind switch
        {
            SplineCantSegmentKind.TransitionToRadian => "目標値 (rad)",
            SplineCantSegmentKind.TransitionToDegree => "目標値 (°)",
            SplineCantSegmentKind.TransitionToPercent => "目標値 (%)",
            SplineCantSegmentKind.TransitionToHeight => "カント量 H (m)",
            _ => "目標値",
        };
    }

    /// <summary>Formats any supported domain enum value to its unified Japanese display label.</summary>
    public static string FormatEnum(object? value)
    {
        return value switch
        {
            ModelColliderKind colliderKind => GetModelColliderLabel(colliderKind),
            TextureSampleModeModel sampleMode => GetTextureSampleModeLabel(sampleMode),
            LaneFlowDirections flowDirections => GetLaneFlowDirectionsLabel(flowDirections),
            SplineCurveSegmentKind curveKind => GetSplineCurveSegmentLabel(curveKind),
            SplineGradientSegmentKind gradientKind => GetSplineGradientSegmentLabel(gradientKind),
            SplineCantSegmentKind cantKind => GetSplineCantSegmentLabel(cantKind),
            PortTargetKind portKind => GetPortTargetLabel(portKind),
            JunctionCurveSegmentKind junctionCurveKind => GetJunctionCurveSegmentLabel(junctionCurveKind),
            JunctionWidthSegmentKind junctionWidthKind => GetJunctionWidthSegmentLabel(junctionWidthKind),
            JunctionCurveOriginKind junctionCurveOriginKind => GetJunctionCurveOriginLabel(junctionCurveOriginKind),
            null => string.Empty,
            _ => value.ToString() ?? string.Empty,
        };
    }
}
