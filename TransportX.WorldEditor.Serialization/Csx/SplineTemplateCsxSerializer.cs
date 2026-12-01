using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Serialization.Diagnostics;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parses and generates single-file spline template scripts (<c>Templates/Splines/&lt;Key&gt;.csx</c>).
/// </summary>
public static class SplineTemplateCsxSerializer
{
    public static (SplineTemplateDocument? Document, IReadOnlyList<ParseDiagnostic> Diagnostics) Parse(
        string filePath,
        string sourceText,
        string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sourceText);

        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(filePath, sourceText);
        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>(sliced.Diagnostics);

        foreach (CsxPreBuildBlock orphan in sliced.PreBuildBlocks)
        {
            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                orphan.MarkerStartLine,
                1,
                "スプラインテンプレート内では '// <user-prebuild>' を使用できません。"));
        }

        if (!RoslynCsxHelpers.TryParseEditorGeneratedBlock(
            filePath,
            sliced,
            diagnostics,
            out SyntaxList<StatementSyntax> statements,
            out _,
            out _))
        {
            return (null, diagnostics);
        }

        SplineTemplateDocument doc = new SplineTemplateDocument
        {
            RelativePath = relativePath,
            UserCode = sliced.UserCode,
        };

        string? splineVarName = null;

        foreach (StatementSyntax statement in statements)
        {
            if (statement is EmptyStatementSyntax)
            {
                continue;
            }

            if (splineVarName is null
                && statement is LocalDeclarationStatementSyntax decl
                && decl.Declaration.Variables.Count == 1
                && decl.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax createInv
                && TryParseCreateSpline(createInv, out string templateKey, out string outletLayoutKey))
            {
                splineVarName = decl.Declaration.Variables[0].Identifier.ValueText;
                doc.Key = templateKey;
                doc.OutletLayoutKey = outletLayoutKey;
                continue;
            }

            if (splineVarName is not null
                && statement is ExpressionStatementSyntax exprStmt
                && exprStmt.Expression is InvocationExpressionSyntax inv
                && inv.Expression is MemberAccessExpressionSyntax ma
                && ma.Expression is IdentifierNameSyntax targetIdent
                && targetIdent.Identifier.ValueText == splineVarName)
            {
                string method = ma.Name.Identifier.ValueText;
                SeparatedSyntaxList<ArgumentSyntax> args = inv.ArgumentList.Arguments;

                if (method == CsxApiSymbols.PutProp && TryParseSplineTemplateProp(args, out SplineTemplatePropRule? propRule))
                {
                    doc.Props.Add(propRule!);
                    continue;
                }

                if (method == CsxApiSymbols.PutExtrusion && TryParseSplineTemplateExtrusion(args, out SplineTemplateExtrusionRule? extRule))
                {
                    doc.Extrusions.Add(extRule!);
                    continue;
                }
            }

            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                RoslynCsxHelpers.GetActualLine(sliced, statement),
                RoslynCsxHelpers.GetColumn(statement),
                $"SplineTemplate の <editor-generated> 内で不正または未知のステートメントです: {statement}"));
        }

        if (splineVarName is null && !RoslynCsxHelpers.HasError(diagnostics))
        {
            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                sliced.EditorGeneratedStartLine,
                1,
                "Network.Templates.CreateSpline(...) 宣言が見つかりません。"));
        }

        return RoslynCsxHelpers.HasError(diagnostics) ? (null, diagnostics) : (doc, diagnostics);
    }

    public static string Generate(SplineTemplateDocument document, string editorCsxLoadPath = "../../__Editor.csx")
    {
        ArgumentNullException.ThrowIfNull(editorCsxLoadPath);
        return Generate(document, string.IsNullOrWhiteSpace(editorCsxLoadPath) ? Array.Empty<string>() : [editorCsxLoadPath]);
    }

    public static string Generate(SplineTemplateDocument document, IEnumerable<string> loadDirectives)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(loadDirectives);

        CsxCodeWriter writer = new();
        writer.AppendDeclaration(
            CsxApiSymbols.SplineTemplateVar,
            CsxCodeWriter.FormatCallExpr(
                CsxApiSymbols.NetworkTemplatesPath,
                CsxApiSymbols.CreateSpline,
                CsxCodeWriter.FormatString(document.Key),
                CsxCodeWriter.FormatString(document.OutletLayoutKey)));

        foreach (SplineTemplateExtrusionRule extrusion in document.Extrusions)
        {
            if (extrusion.Key is null)
            {
                writer.AppendCall(
                    CsxApiSymbols.SplineTemplateVar,
                    CsxApiSymbols.PutExtrusion,
                    CsxCodeWriter.FormatString(extrusion.CrossSectionKey),
                    CsxCodeWriter.FormatNumber(extrusion.OffsetX),
                    CsxCodeWriter.FormatNumber(extrusion.OffsetY),
                    CsxCodeWriter.FormatNumber(extrusion.BaseInterval),
                    CsxCodeWriter.FormatNumber(extrusion.MaxDeviation),
                    CsxCodeWriter.FormatNumber(extrusion.MaxAngleDeltaDeg),
                    CsxCodeWriter.FormatNumber(extrusion.VIntervalScale),
                    CsxCodeWriter.FormatNumber(extrusion.VOffset),
                    CsxCodeWriter.FormatNumber(extrusion.From));
            }
            else
            {
                writer.AppendCall(
                    CsxApiSymbols.SplineTemplateVar,
                    CsxApiSymbols.PutExtrusion,
                    CsxCodeWriter.FormatString(extrusion.Key),
                    CsxCodeWriter.FormatString(extrusion.CrossSectionKey),
                    CsxCodeWriter.FormatNumber(extrusion.OffsetX),
                    CsxCodeWriter.FormatNumber(extrusion.OffsetY),
                    CsxCodeWriter.FormatNumber(extrusion.BaseInterval),
                    CsxCodeWriter.FormatNumber(extrusion.MaxDeviation),
                    CsxCodeWriter.FormatNumber(extrusion.MaxAngleDeltaDeg),
                    CsxCodeWriter.FormatNumber(extrusion.VIntervalScale),
                    CsxCodeWriter.FormatNumber(extrusion.VOffset),
                    CsxCodeWriter.FormatNumber(extrusion.From));
            }
        }

        foreach (SplineTemplatePropRule prop in document.Props)
        {
            if (prop.Key is null)
            {
                writer.AppendCall(
                    CsxApiSymbols.SplineTemplateVar,
                    CsxApiSymbols.PutProp,
                    CsxCodeWriter.FormatStringArray(prop.ModelKeys),
                    CsxCodeWriter.FormatPoseArgs(prop.Pose),
                    CsxCodeWriter.FormatNumber(prop.From),
                    CsxCodeWriter.FormatNumber(prop.Span),
                    CsxCodeWriter.FormatNumber(prop.Interval));
            }
            else
            {
                writer.AppendCall(
                    CsxApiSymbols.SplineTemplateVar,
                    CsxApiSymbols.PutProp,
                    CsxCodeWriter.FormatString(prop.Key),
                    CsxCodeWriter.FormatStringArray(prop.ModelKeys),
                    CsxCodeWriter.FormatPoseArgs(prop.Pose),
                    CsxCodeWriter.FormatNumber(prop.From),
                    CsxCodeWriter.FormatNumber(prop.Span),
                    CsxCodeWriter.FormatNumber(prop.Interval));
            }
        }

        return RoslynCsxHelpers.WrapCanonicalCsxFile(loadDirectives, writer.ToCode(), document.UserCode);
    }

    private static bool TryParseCreateSpline(InvocationExpressionSyntax invocation, out string key, out string layoutKey)
    {
        key = string.Empty;
        layoutKey = string.Empty;

        if (invocation.Expression is not MemberAccessExpressionSyntax ma
            || ma.Name.Identifier.ValueText != CsxApiSymbols.CreateSpline
            || !RoslynCsxHelpers.TryBuildMemberAccessPath(ma.Expression, out string receiverPath)
            || receiverPath != CsxApiSymbols.NetworkTemplatesPath)
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;
        if (args.Count != 2)
        {
            return false;
        }

        return RoslynCsxHelpers.TryGetString(args[0].Expression, out key)
            && RoslynCsxHelpers.TryGetString(args[1].Expression, out layoutKey);
    }

    private static bool TryParseSplineTemplateProp(SeparatedSyntaxList<ArgumentSyntax> args, out SplineTemplatePropRule? rule)
    {
        return CurveRuleCsxCodec.TryParseSplineTemplateProp(args, LiteralCsxValueResolver.Instance, out rule);
    }

    private static bool TryParseSplineTemplateExtrusion(
        SeparatedSyntaxList<ArgumentSyntax> args,
        out SplineTemplateExtrusionRule? rule)
    {
        return CurveRuleCsxCodec.TryParseSplineTemplateExtrusion(args, LiteralCsxValueResolver.Instance, out rule);
    }
}
