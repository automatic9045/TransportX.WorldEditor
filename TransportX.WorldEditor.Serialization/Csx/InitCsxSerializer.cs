using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Serialization.Diagnostics;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parses and generates the canonical <c>Init.csx</c> resource/traffic configuration script.
/// </summary>
public static class InitCsxSerializer
{
    public static (InitDocument? Document, IReadOnlyList<ParseDiagnostic> Diagnostics) Parse(
        string filePath,
        string sourceText,
        string relativePath = "Init.csx")
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sourceText);

        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(filePath, sourceText);
        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>(sliced.Diagnostics);
        if (0 < sliced.PreBuildBlocks.Count)
        {
            foreach (CsxPreBuildBlock orphan in sliced.PreBuildBlocks)
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    orphan.MarkerStartLine,
                    1,
                    "Init.csx 内では '// <user-prebuild>' を使用できません。"));
            }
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

        InitDocument doc = new InitDocument
        {
            RelativePath = relativePath,
            UserCode = sliced.UserCode,
        };

        foreach (StatementSyntax statement in statements)
        {
            if (statement is EmptyStatementSyntax)
            {
                continue;
            }

            if (statement is not ExpressionStatementSyntax exprStmt
                || exprStmt.Expression is not InvocationExpressionSyntax invocation)
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    RoslynCsxHelpers.GetActualLine(sliced, statement),
                    RoslynCsxHelpers.GetColumn(statement),
                    "Init.csx の <editor-generated> 内に正規形以外のステートメントが含まれています。"));
                continue;
            }

            if (!TryParseInitInvocation(invocation, doc))
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    RoslynCsxHelpers.GetActualLine(sliced, invocation),
                    RoslynCsxHelpers.GetColumn(invocation),
                    $"Init.csx の <editor-generated> 内で許可されていない呼び出しです: {invocation}"));
            }
        }

        return RoslynCsxHelpers.HasError(diagnostics) ? (null, diagnostics) : (doc, diagnostics);
    }

    /// <summary>
    /// Best-effort read-only extraction for hand-written <c>Init.csx</c> files that lack
    /// <c>&lt;editor-generated&gt;</c> markers, so asset lists, cross-sections, and lane layouts
    /// remain inspectable and editable in the GUI while keeping <c>Init.csx</c> protected.
    /// </summary>
    public static void PopulateFallback(string sourceText, string relativePath, InitDocument doc)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(doc);

        doc.RelativePath = relativePath;
        doc.ModelLists.Clear();
        doc.SoundLists.Clear();
        doc.CrossSectionLists.Clear();
        doc.LaneTraffic.Types.Clear();
        doc.LaneTraffic.Groups.Clear();
        doc.LaneLayouts.Clear();
        doc.LaneLayoutOppositions.Clear();

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText);
        SyntaxNode root = tree.GetRoot();

        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            TryParseInitInvocation(invocation, doc);
        }
    }

    public static string Generate(InitDocument document, string editorCsxLoadPath = "__Editor.csx")
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(editorCsxLoadPath);

        CsxCodeWriter writer = new();
        foreach (AssetListLoadReference list in document.ModelLists)
        {
            if (string.IsNullOrEmpty(list.BundleKey))
            {
                writer.AppendCall(CsxApiSymbols.Models, CsxApiSymbols.LoadList, CsxCodeWriter.FormatString(list.RelativePath));
            }
            else
            {
                writer.AppendCall(
                    CsxApiSymbols.Models,
                    CsxApiSymbols.LoadList,
                    CsxCodeWriter.FormatString(list.BundleKey),
                    CsxCodeWriter.FormatString(list.RelativePath));
            }
        }

        foreach (AssetListLoadReference list in document.SoundLists)
        {
            if (string.IsNullOrEmpty(list.BundleKey))
            {
                writer.AppendCall(CsxApiSymbols.Sounds, CsxApiSymbols.LoadList, CsxCodeWriter.FormatString(list.RelativePath));
            }
            else
            {
                writer.AppendCall(
                    CsxApiSymbols.Sounds,
                    CsxApiSymbols.LoadList,
                    CsxCodeWriter.FormatString(list.BundleKey),
                    CsxCodeWriter.FormatString(list.RelativePath));
            }
        }

        if (0 < document.CrossSectionLists.Count)
        {
            writer.AppendBlankLineIfNotEmpty();
        }

        foreach (string csListPath in document.CrossSectionLists)
        {
            writer.AppendCall(CsxApiSymbols.CrossSections, CsxApiSymbols.LoadList, CsxCodeWriter.FormatString(csListPath));
        }

        if (0 < document.LaneTraffic.Types.Count || 0 < document.LaneTraffic.Groups.Count)
        {
            writer.AppendBlankLineIfNotEmpty();
        }

        foreach (LaneTrafficTypeDefinition typeDef in document.LaneTraffic.Types)
        {
            writer.AppendCall(
                CsxApiSymbols.NetworkLaneTrafficPath,
                CsxApiSymbols.AddType,
                CsxCodeWriter.FormatString(typeDef.Key),
                CsxCodeWriter.FormatString(typeDef.DisplayName),
                CsxCodeWriter.FormatString(typeDef.ColorHex));
        }

        foreach (LaneTrafficGroupDefinition groupDef in document.LaneTraffic.Groups)
        {
            string joined = string.Join("|", groupDef.TypeKeys);
            writer.AppendCall(
                CsxApiSymbols.NetworkLaneTrafficPath,
                CsxApiSymbols.AddGroup,
                CsxCodeWriter.FormatString(groupDef.Key),
                CsxCodeWriter.FormatString(joined),
                CsxCodeWriter.FormatString(groupDef.ColorHex));
        }

        if (0 < document.LaneLayouts.Count || 0 < document.LaneLayoutOppositions.Count)
        {
            writer.AppendBlankLineIfNotEmpty();
        }

        foreach (ResourceLoadReference layout in document.LaneLayouts)
        {
            writer.AppendCall(
                CsxApiSymbols.NetworkLaneLayoutsPath,
                CsxApiSymbols.Load,
                CsxCodeWriter.FormatString(layout.Key),
                CsxCodeWriter.FormatString(layout.RelativePath));
        }

        foreach (LaneLayoutOppositionReference opposition in document.LaneLayoutOppositions)
        {
            writer.AppendCall(
                CsxApiSymbols.NetworkLaneLayoutsPath,
                CsxApiSymbols.AddOpposition,
                CsxCodeWriter.FormatString(opposition.Key),
                CsxCodeWriter.FormatString(opposition.BaseKey));
        }

        return RoslynCsxHelpers.WrapCanonicalCsxFile([editorCsxLoadPath], writer.ToCode(), document.UserCode);
    }

    private static bool TryParseInitInvocation(InvocationExpressionSyntax invocation, InitDocument doc)
    {
        return InitCsxCodec.TryParseInvocation(invocation, LiteralCsxValueResolver.Instance, doc);
    }
}
