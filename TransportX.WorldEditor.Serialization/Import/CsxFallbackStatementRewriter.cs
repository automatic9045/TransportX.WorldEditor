using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Serialization.Csx;

namespace TransportX.WorldEditor.Serialization.Import;

/// <summary>
/// Rewrites unrecognized statements and fluent method chains into canonical
/// <c>&lt;user-code&gt;</c> / <c>PreBuildUserCode</c> snippets during script import.
/// </summary>
internal static class CsxFallbackStatementRewriter
{
    public static string? RewriteStatement(
        StatementSyntax statement,
        IReadOnlyDictionary<string, string> identifierMap,
        IReadOnlyDictionary<string, double> scalarSnapshot)
    {
        StatementSyntax rewritten = ImportExpressionEvaluator.RewriteSyntaxForUserCode(
            statement,
            identifierMap,
            scalarSnapshot);

        string text = rewritten.ToString().TrimEnd();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static bool AppendRewrittenChain(
        StringBuilder sb,
        string targetExpr,
        IReadOnlyList<InvocationExpressionSyntax> calls,
        IReadOnlyDictionary<string, string> identifierMap,
        IReadOnlyDictionary<string, double> scalarSnapshot)
    {
        if (calls.Count == 0)
        {
            return false;
        }

        string body = FormatChainBody(calls, identifierMap, scalarSnapshot);
        sb.Append(targetExpr).Append(body).Append(";\n");
        return true;
    }

    public static string FormatChainBody(
        IReadOnlyList<InvocationExpressionSyntax> calls,
        IReadOnlyDictionary<string, string> identifierMap,
        IReadOnlyDictionary<string, double> scalarSnapshot)
    {
        StringBuilder sb = new();
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? methodName = RoslynCsxHelpers.GetInvokedMethodName(call);
            ArgumentListSyntax rewrittenArgs = ImportExpressionEvaluator.RewriteSyntaxForUserCode(
                call.ArgumentList,
                identifierMap,
                scalarSnapshot);
            sb.Append('.').Append(methodName ?? call.Expression.ToString()).Append(rewrittenArgs.ToString());
        }

        return sb.ToString();
    }

    public static string? FormatPreBuildUserCode(
        string canonicalFactoryVar,
        IReadOnlyList<string> rawTails,
        out int appendedCount)
    {
        appendedCount = rawTails.Count;
        if (rawTails.Count == 0)
        {
            return null;
        }

        StringBuilder sb = new();
        foreach (string rawTail in rawTails)
        {
            sb.Append(canonicalFactoryVar).Append(rawTail).Append(";\n");
        }

        string preBuild = sb.ToString().TrimEnd('\r', '\n');
        return string.IsNullOrWhiteSpace(preBuild) ? null : preBuild;
    }

    public static void AppendIndentedBlock(StringBuilder sb, string block)
    {
        string[] lines = block.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                sb.Append('\n');
            }
            else
            {
                sb.Append(line).Append('\n');
            }
        }
    }
}
