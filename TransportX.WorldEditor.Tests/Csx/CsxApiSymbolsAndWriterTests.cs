using System;
using System.Collections.Generic;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Lists;
using Xunit;

namespace TransportX.WorldEditor.Tests.Csx;

public sealed class CsxApiSymbolsAndWriterTests
{
    [Fact]
    public void CsxApiSymbols_AllSegmentKindEnums_RoundTripThroughMethodNames()
    {
        foreach (SplineCurveSegmentKind kind in Enum.GetValues<SplineCurveSegmentKind>())
        {
            string method = CsxApiSymbols.GetMethodName(kind);
            Assert.True(CsxApiSymbols.TryParseSplineCurveKind(method, out SplineCurveSegmentKind parsed));
            Assert.Equal(kind, parsed);
        }

        foreach (SplineGradientSegmentKind kind in Enum.GetValues<SplineGradientSegmentKind>())
        {
            string method = CsxApiSymbols.GetMethodName(kind);
            Assert.True(CsxApiSymbols.TryParseSplineGradientKind(method, out SplineGradientSegmentKind parsed));
            Assert.Equal(kind, parsed);
        }

        foreach (SplineCantSegmentKind kind in Enum.GetValues<SplineCantSegmentKind>())
        {
            string method = CsxApiSymbols.GetMethodName(kind);
            Assert.True(CsxApiSymbols.TryParseSplineCantKind(method, out SplineCantSegmentKind parsed));
            Assert.Equal(kind, parsed);
        }

        foreach (JunctionCurveSegmentKind kind in Enum.GetValues<JunctionCurveSegmentKind>())
        {
            string method = CsxApiSymbols.GetMethodName(kind);
            Assert.True(CsxApiSymbols.TryParseJunctionCurveKind(method, out JunctionCurveSegmentKind parsed));
            Assert.Equal(kind, parsed);
        }

        foreach (JunctionWidthSegmentKind kind in Enum.GetValues<JunctionWidthSegmentKind>())
        {
            string method = CsxApiSymbols.GetMethodName(kind);
            Assert.True(CsxApiSymbols.TryParseJunctionWidthKind(method, out JunctionWidthSegmentKind parsed));
            Assert.Equal(kind, parsed);
        }

        Assert.False(CsxApiSymbols.TryParseSplineCurveKind("UnknownMethod", out _));
        Assert.False(CsxApiSymbols.TryParseSplineGradientKind("UnknownMethod", out _));
        Assert.False(CsxApiSymbols.TryParseSplineCantKind("UnknownMethod", out _));
        Assert.False(CsxApiSymbols.TryParseJunctionCurveKind("UnknownMethod", out _));
        Assert.False(CsxApiSymbols.TryParseJunctionWidthKind("UnknownMethod", out _));
    }

    [Fact]
    public void ModelListTokens_AllColliderKinds_RoundTripCaseInsensitively()
    {
        foreach (ModelColliderKind kind in Enum.GetValues<ModelColliderKind>())
        {
            string directiveName = ModelListTokens.GetDirectiveName(kind);
            Assert.Equal($"${directiveName}", ModelListTokens.FormatDirective(kind));
            Assert.True(ModelListTokens.TryParseColliderKind(directiveName, out ModelColliderKind exact));
            Assert.Equal(kind, exact);
            Assert.True(ModelListTokens.TryParseColliderKind(directiveName.ToLowerInvariant(), out ModelColliderKind lower));
            Assert.Equal(kind, lower);
        }

        Assert.False(ModelListTokens.TryParseColliderKind("UnknownCollider", out _));
    }

    [Fact]
    public void CsxCodeWriter_FormatsCallsChainsAndOutAnchorsDeterministically()
    {
        HashSet<string> declared = new(StringComparer.Ordinal);
        Assert.Equal("out var s_a1", CsxCodeWriter.FormatOutAnchor("a1", declared));
        Assert.Equal("out s_a1", CsxCodeWriter.FormatOutAnchor("a1", declared));

        CsxCodeWriter writer = new();
        writer.AppendDisplayDirective("Main Road");
        writer.AppendVarOrAssign(true, CsxApiSymbols.SplineFactoryVar,
            CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, "0", "0"),
                CsxApiSymbols.BeginSpline,
                CsxCodeWriter.FormatNullableString("Road"),
                "0, 0, 0, 0, 0, 0"));
        writer.BeginFluentChain($"{CsxApiSymbols.SplineFactoryVar}.{CsxApiSymbols.Curves}");
        writer.AppendFluentStep(CsxApiSymbols.CurveStraight, "50", CsxCodeWriter.FormatOutAnchor("end", declared));
        writer.EndStatement();
        writer.AppendCall(CsxApiSymbols.SplineFactoryVar, CsxApiSymbols.Build);

        string expected =
            "    // <display name=\"Main Road\" />\n"
            + "    var fSpline = Chunks[0, 0].BeginSpline(\"Road\", 0, 0, 0, 0, 0, 0);\n"
            + "    fSpline.Curves\n"
            + "        .Straight(50, out var s_end);\n"
            + "    fSpline.Build();\n";

        Assert.Equal(expected, writer.ToCode());
    }
}
