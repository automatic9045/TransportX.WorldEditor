using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Classification result for a standalone TransportX template <c>.csx</c> script.
/// </summary>
public enum CsxTemplateKind
{
    Unknown,
    SplineTemplate,
    JunctionTemplate,
    Ambiguous,
}

/// <summary>
/// Classifies standalone <c>.csx</c> template scripts using Roslyn AST inspection
/// and extracts preserved <c>#load</c> directives.
/// </summary>
public static class CsxTemplateClassifier
{
    private static readonly CSharpParseOptions ScriptParseOptions = new(
        LanguageVersion.Latest,
        DocumentationMode.None,
        SourceCodeKind.Script);

    public static CsxTemplateKind Classify(string sourceText)
    {
        ArgumentNullException.ThrowIfNull(sourceText);

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, ScriptParseOptions);
        SyntaxNode root = tree.GetRoot();

        bool hasSpline = false;
        bool hasJunction = false;

        foreach (InvocationExpressionSyntax invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
            {
                continue;
            }

            string receiver = memberAccess.Expression.ToString();
            if (!string.Equals(receiver, CsxApiSymbols.NetworkTemplatesPath, StringComparison.Ordinal))
            {
                continue;
            }

            string method = memberAccess.Name.Identifier.ValueText;
            if (string.Equals(method, CsxApiSymbols.CreateSpline, StringComparison.Ordinal))
            {
                hasSpline = true;
            }
            else if (string.Equals(method, CsxApiSymbols.CreateJunction, StringComparison.Ordinal))
            {
                hasJunction = true;
            }
        }

        if (hasSpline && hasJunction)
        {
            return CsxTemplateKind.Ambiguous;
        }

        if (hasSpline)
        {
            return CsxTemplateKind.SplineTemplate;
        }

        if (hasJunction)
        {
            return CsxTemplateKind.JunctionTemplate;
        }

        return CsxTemplateKind.Unknown;
    }

    public static IReadOnlyList<string> ExtractLoadDirectives(string filePath, string sourceText)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sourceText);

        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(filePath, sourceText);
        return sliced.LoadDirectives;
    }
}
