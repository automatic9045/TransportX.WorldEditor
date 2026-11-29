using System;
using System.Collections.Generic;
using System.Globalization;
using TransportX.WorldEditor.Converters;
using TransportX.WorldEditor.Core.Localization;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.ViewModels.Dock;
using Xunit;

namespace TransportX.WorldEditor.Tests.Localization;

public sealed class EditorDisplayLabelsTests
{
    public static IEnumerable<object[]> AllSupportedDomainEnums()
    {
        foreach (ModelColliderKind value in Enum.GetValues<ModelColliderKind>())
        {
            yield return [value];
        }

        foreach (TextureSampleModeModel value in Enum.GetValues<TextureSampleModeModel>())
        {
            yield return [value];
        }

        foreach (LaneFlowDirections value in Enum.GetValues<LaneFlowDirections>())
        {
            yield return [value];
        }

        foreach (SplineCurveSegmentKind value in Enum.GetValues<SplineCurveSegmentKind>())
        {
            yield return [value];
        }

        foreach (SplineGradientSegmentKind value in Enum.GetValues<SplineGradientSegmentKind>())
        {
            yield return [value];
        }

        foreach (SplineCantSegmentKind value in Enum.GetValues<SplineCantSegmentKind>())
        {
            yield return [value];
        }

        foreach (PortTargetKind value in Enum.GetValues<PortTargetKind>())
        {
            yield return [value];
        }

        foreach (JunctionCurveSegmentKind value in Enum.GetValues<JunctionCurveSegmentKind>())
        {
            yield return [value];
        }

        foreach (JunctionWidthSegmentKind value in Enum.GetValues<JunctionWidthSegmentKind>())
        {
            yield return [value];
        }

        foreach (JunctionCurveOriginKind value in Enum.GetValues<JunctionCurveOriginKind>())
        {
            yield return [value];
        }
    }

    [Theory]
    [MemberData(nameof(AllSupportedDomainEnums))]
    public void FormatEnum_AndConverter_MapEveryEnumMemberToLocalizedJapaneseLabel(Enum enumValue)
    {
        string label = EditorDisplayLabels.FormatEnum(enumValue);
        Assert.False(string.IsNullOrWhiteSpace(label));
        Assert.NotEqual(enumValue.ToString(), label);

        EnumDisplayLabelConverter converter = new();
        object? converted = converter.Convert(enumValue, typeof(string), null, CultureInfo.InvariantCulture);
        Assert.Equal(label, converted);
    }

    [Fact]
    public void GetSplineTrackLabel_CoversAllSevenTracksConsistentWithEnum()
    {
        string[] expected =
        [
            "平面曲線",
            "縦断曲線",
            "カント",
            "プロップ",
            "プロップスキップ",
            "押し出し",
            "押し出しスキップ",
        ];

        for (int row = 0; row < expected.Length; row++)
        {
            Assert.Equal(expected[row], EditorDisplayLabels.GetSplineTrackLabel(row));
        }

        Assert.Equal(string.Empty, EditorDisplayLabels.GetSplineTrackLabel(-1));
        Assert.Equal(string.Empty, EditorDisplayLabels.GetSplineTrackLabel(7));

        SplineTimelineBlockItem block = new(
            SplineTimelineTrackKind.Extrusions,
            0,
            0.0,
            10.0,
            "Road1L",
            null);
        Assert.Equal("押し出し", block.TrackDisplayName);
    }

    [Fact]
    public void ParameterAndTooltipHelpers_ReturnUnifiedJapaneseStrings()
    {
        Assert.Equal("↑流入", EditorDisplayLabels.GetLaneFlowDirectionBadge(LaneFlowDirections.In));
        Assert.Equal("↓流出", EditorDisplayLabels.GetLaneFlowDirectionBadge(LaneFlowDirections.Out));
        Assert.Equal("↕双方向", EditorDisplayLabels.GetLaneFlowDirectionBadge(LaneFlowDirections.InOut));

        Assert.Equal("曲率 κ (1/m)", EditorDisplayLabels.GetSplineCurveValueLabel(SplineCurveSegmentKind.ByCurvature));
        Assert.Equal("半径 R (m)", EditorDisplayLabels.GetSplineCurveValueLabel(SplineCurveSegmentKind.ByRadius));
        Assert.Equal("変化量", EditorDisplayLabels.GetSplineGradientDeltaLabel(SplineGradientSegmentKind.Constant));
        Assert.Equal("目標値", EditorDisplayLabels.GetSplineCantTargetLabel(SplineCantSegmentKind.Constant));

        Assert.Contains("テレポート", EditorDisplayLabels.ForceConnectTooltip, StringComparison.Ordinal);
        Assert.Contains("補間", EditorDisplayLabels.BezierConnectTooltip, StringComparison.Ordinal);
        Assert.Contains("延長", EditorDisplayLabels.ExtendTooltip, StringComparison.Ordinal);
    }
}
