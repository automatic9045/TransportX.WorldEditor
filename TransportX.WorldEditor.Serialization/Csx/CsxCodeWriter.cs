using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TransportX.WorldEditor.Core.Models.Primitives;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Structured code writer for emitting canonical TransportX <c>.csx</c> statements,
/// fluent method chains, anchor <c>out</c> declarations, and display directives without
/// scattering raw string formatting across serializers.
/// </summary>
public sealed class CsxCodeWriter
{
    public const string DefaultIndent = "    ";
    public const string DefaultChainIndent = "        ";

    private readonly StringBuilder Buffer = new();
    private readonly string BaseIndent;
    private readonly string ChainIndent;

    public CsxCodeWriter(string baseIndent = DefaultIndent, string chainIndent = DefaultChainIndent)
    {
        ArgumentNullException.ThrowIfNull(baseIndent);
        ArgumentNullException.ThrowIfNull(chainIndent);
        BaseIndent = baseIndent;
        ChainIndent = chainIndent;
    }

    public int Length => Buffer.Length;

    public void AppendBlankLine()
    {
        Buffer.Append('\n');
    }

    public void AppendBlankLineIfNotEmpty()
    {
        if (0 < Buffer.Length)
        {
            Buffer.Append('\n');
        }
    }

    public void AppendRaw(string text)
    {
        Buffer.Append(text);
    }

    public void AppendLine(string line)
    {
        Buffer.Append(BaseIndent).Append(line).Append('\n');
    }

    public void AppendDisplayDirective(string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            Buffer.Append(RoslynCsxHelpers.FormatDisplayDirective(BaseIndent, displayName));
        }
    }

    public void AppendCall(string targetExpr, string methodName, params ReadOnlySpan<string> args)
    {
        Buffer.Append(BaseIndent)
            .Append(targetExpr)
            .Append('.')
            .Append(methodName)
            .Append('(');
        AppendJoinedArgs(args);
        Buffer.Append(");\n");
    }

    public void AppendDeclaration(string varName, string rhsExpr)
    {
        Buffer.Append(BaseIndent)
            .Append("var ")
            .Append(varName)
            .Append(" = ")
            .Append(rhsExpr)
            .Append(";\n");
    }

    public void AppendVarOrAssign(bool declareVar, string varName, string rhsExpr)
    {
        Buffer.Append(BaseIndent);
        if (declareVar)
        {
            Buffer.Append("var ");
        }

        Buffer.Append(varName)
            .Append(" = ")
            .Append(rhsExpr)
            .Append(";\n");
    }

    public void AppendAssignment(string lhsExpr, string rhsExpr)
    {
        Buffer.Append(BaseIndent)
            .Append(lhsExpr)
            .Append(" = ")
            .Append(rhsExpr)
            .Append(";\n");
    }

    public void BeginFluentChain(string targetExpr)
    {
        Buffer.Append(BaseIndent).Append(targetExpr);
    }

    public void AppendFluentStep(string methodName, params ReadOnlySpan<string> args)
    {
        Buffer.Append('\n')
            .Append(ChainIndent)
            .Append('.')
            .Append(methodName)
            .Append('(');
        AppendJoinedArgs(args);
        Buffer.Append(')');
    }

    public void EndStatement()
    {
        Buffer.Append(";\n");
    }

    public void AppendPreBuildBlock(string? preBuildUserCode)
    {
        if (preBuildUserCode is null)
        {
            return;
        }

        Buffer.Append(BaseIndent).Append("// <user-prebuild>\n");
        RoslynCsxHelpers.AppendIndentedUserBlock(Buffer, preBuildUserCode);
        Buffer.Append(BaseIndent).Append("// </user-prebuild>\n");
    }

    public string ToCode()
    {
        return Buffer.ToString();
    }

    public static string FormatCallExpr(string targetExpr, string methodName, params ReadOnlySpan<string> args)
    {
        StringBuilder sb = new();
        sb.Append(targetExpr).Append('.').Append(methodName).Append('(');
        for (int i = 0; i < args.Length; i++)
        {
            if (0 < i)
            {
                sb.Append(", ");
            }

            sb.Append(args[i]);
        }

        sb.Append(')');
        return sb.ToString();
    }

    public static string FormatIndexer(string targetExpr, params ReadOnlySpan<string> indexArgs)
    {
        StringBuilder sb = new();
        sb.Append(targetExpr).Append('[');
        for (int i = 0; i < indexArgs.Length; i++)
        {
            if (0 < i)
            {
                sb.Append(", ");
            }

            sb.Append(indexArgs[i]);
        }

        sb.Append(']');
        return sb.ToString();
    }

    public static string FormatOutAnchor(string anchorId, HashSet<string> declaredAnchors)
    {
        ArgumentNullException.ThrowIfNull(declaredAnchors);
        string varName = DistanceExprCodec.FormatAnchorVariableName(anchorId);
        return declaredAnchors.Add(varName) ? $"out var {varName}" : $"out {varName}";
    }

    public static string FormatNumber(double value)
    {
        return DistanceExprCodec.FormatNumber(value);
    }

    public static string FormatInt(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatString(string value)
    {
        return RoslynCsxHelpers.FormatStringLiteral(value);
    }

    public static string FormatNullableString(string? value)
    {
        return RoslynCsxHelpers.FormatNullableStringLiteral(value);
    }

    public static string FormatStringArray(IReadOnlyList<string> values)
    {
        return RoslynCsxHelpers.FormatStringArray(values);
    }

    public static string FormatPoseArgs(PoseDegreesModel pose)
    {
        return RoslynCsxHelpers.FormatPoseArgs(pose);
    }

    private void AppendJoinedArgs(ReadOnlySpan<string> args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (0 < i)
            {
                Buffer.Append(", ");
            }

            Buffer.Append(args[i]);
        }
    }
}
