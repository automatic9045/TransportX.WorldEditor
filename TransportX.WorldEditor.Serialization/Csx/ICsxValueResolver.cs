using System;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Serialization.Import;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Abstracts AST expression evaluation so canonical `.csx` serializers (literal expressions)
/// and the external script importer (scoped constants, arithmetic, variables, anchor aliases)
/// share the exact same codec parsers without code duplication.
/// </summary>
internal interface ICsxValueResolver
{
    bool TryGetDouble(ExpressionSyntax expression, out double value);
    bool TryGetInt(ExpressionSyntax expression, out int value);
    bool TryGetString(ExpressionSyntax expression, out string value);
    bool TryGetNullableString(ExpressionSyntax expression, out string? value);
    bool TryGetStringList(ExpressionSyntax expression, out List<string> values);
    bool TryGetAnchoredDistance(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out AnchoredDistance result,
        out bool isDoubleMaxValue);
    bool TryReadOutAnchor(ArgumentSyntax argument, out string? anchorId);
}

/// <summary>
/// Literal-only value resolver used by canonical <c>&lt;editor-generated&gt;</c> `.csx` parsers.
/// </summary>
internal sealed class LiteralCsxValueResolver : ICsxValueResolver
{
    public static LiteralCsxValueResolver Instance { get; } = new();

    private LiteralCsxValueResolver()
    {
    }

    public bool TryGetDouble(ExpressionSyntax expression, out double value)
    {
        return RoslynCsxHelpers.TryGetDouble(expression, out value);
    }

    public bool TryGetInt(ExpressionSyntax expression, out int value)
    {
        return RoslynCsxHelpers.TryGetInt(expression, out value);
    }

    public bool TryGetString(ExpressionSyntax expression, out string value)
    {
        return RoslynCsxHelpers.TryGetString(expression, out value);
    }

    public bool TryGetNullableString(ExpressionSyntax expression, out string? value)
    {
        return RoslynCsxHelpers.TryGetNullableString(expression, out value);
    }

    public bool TryGetStringList(ExpressionSyntax expression, out List<string> values)
    {
        return RoslynCsxHelpers.TryGetStringList(expression, out values);
    }

    public bool TryGetAnchoredDistance(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out AnchoredDistance result,
        out bool isDoubleMaxValue)
    {
        return DistanceExprCodec.TryParse(expression, out result, out isDoubleMaxValue);
    }

    public bool TryReadOutAnchor(ArgumentSyntax argument, out string? anchorId)
    {
        return RoslynCsxHelpers.IsCanonicalOutAnchorArgument(argument, out anchorId);
    }
}

/// <summary>
/// Expression-evaluating value resolver backed by <see cref="ImportExpressionEvaluator"/> for
/// importing arbitrary hand-written TransportX `.csx` scripts.
/// </summary>
internal sealed class EvaluatingCsxValueResolver : ICsxValueResolver
{
    private readonly ImportExpressionEvaluator Evaluator;
    private readonly Func<string, string>? AllocateOutAnchor;

    public EvaluatingCsxValueResolver(
        ImportExpressionEvaluator evaluator,
        Func<string, string>? allocateOutAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(evaluator);
        Evaluator = evaluator;
        AllocateOutAnchor = allocateOutAnchor;
    }

    public bool TryGetDouble(ExpressionSyntax expression, out double value)
    {
        return Evaluator.TryEvalDouble(expression, out value);
    }

    public bool TryGetInt(ExpressionSyntax expression, out int value)
    {
        return Evaluator.TryEvalInt(expression, out value);
    }

    public bool TryGetString(ExpressionSyntax expression, out string value)
    {
        return Evaluator.TryEvalString(expression, out value);
    }

    public bool TryGetNullableString(ExpressionSyntax expression, out string? value)
    {
        return Evaluator.TryEvalNullableString(expression, out value);
    }

    public bool TryGetStringList(ExpressionSyntax expression, out List<string> values)
    {
        return Evaluator.TryEvalStringList(expression, out values);
    }

    public bool TryGetAnchoredDistance(
        ExpressionSyntax expression,
        IReadOnlyDictionary<string, string>? anchorAliases,
        out AnchoredDistance result,
        out bool isDoubleMaxValue)
    {
        IReadOnlyDictionary<string, string> aliases = anchorAliases ?? EmptyAliases;
        return Evaluator.TryEvalAnchoredDistance(expression, aliases, out result, out isDoubleMaxValue);
    }

    public bool TryReadOutAnchor(ArgumentSyntax argument, out string? anchorId)
    {
        anchorId = null;
        if (!RoslynCsxHelpers.IsOutArgument(argument, out string? rawAnchor))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(rawAnchor))
        {
            anchorId = AllocateOutAnchor is not null ? AllocateOutAnchor(rawAnchor) : rawAnchor;
        }

        return true;
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyAliases =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

internal static class CsxValueResolverExtensions
{
    public static bool TryReadPose6(
        this ICsxValueResolver resolver,
        SeparatedSyntaxList<ArgumentSyntax> args,
        int startIndex,
        out PoseDegreesModel pose)
    {
        pose = PoseDegreesModel.Identity;
        if (args.Count < startIndex + 6)
        {
            return false;
        }

        if (!resolver.TryGetDouble(args[startIndex].Expression, out double x)
            || !resolver.TryGetDouble(args[startIndex + 1].Expression, out double y)
            || !resolver.TryGetDouble(args[startIndex + 2].Expression, out double z)
            || !resolver.TryGetDouble(args[startIndex + 3].Expression, out double rx)
            || !resolver.TryGetDouble(args[startIndex + 4].Expression, out double ry)
            || !resolver.TryGetDouble(args[startIndex + 5].Expression, out double rz))
        {
            return false;
        }

        pose = new PoseDegreesModel(x, y, z, rx, ry, rz);
        return true;
    }

    public static bool TryReadPose3Or6(
        this ICsxValueResolver resolver,
        SeparatedSyntaxList<ArgumentSyntax> args,
        int startIndex,
        out PoseDegreesModel pose)
    {
        pose = PoseDegreesModel.Identity;
        int remaining = args.Count - startIndex;
        if (remaining != 3 && remaining != 6)
        {
            return false;
        }

        if (!resolver.TryGetDouble(args[startIndex].Expression, out double x)
            || !resolver.TryGetDouble(args[startIndex + 1].Expression, out double y)
            || !resolver.TryGetDouble(args[startIndex + 2].Expression, out double z))
        {
            return false;
        }

        double rx = 0.0;
        double ry = 0.0;
        double rz = 0.0;
        if (remaining == 6)
        {
            if (!resolver.TryGetDouble(args[startIndex + 3].Expression, out rx)
                || !resolver.TryGetDouble(args[startIndex + 4].Expression, out ry)
                || !resolver.TryGetDouble(args[startIndex + 5].Expression, out rz))
            {
                return false;
            }
        }

        pose = new PoseDegreesModel(x, y, z, rx, ry, rz);
        return true;
    }

    public static bool TryParseChunksIndexer(
        this ICsxValueResolver resolver,
        ExpressionSyntax expr,
        out ChunkIndexModel chunk)
    {
        chunk = ChunkIndexModel.Zero;
        if (expr is not ElementAccessExpressionSyntax elemAccess
            || elemAccess.Expression is not IdentifierNameSyntax chunksIdent
            || chunksIdent.Identifier.ValueText != CsxApiSymbols.Chunks
            || elemAccess.ArgumentList.Arguments.Count != 2
            || !resolver.TryGetInt(elemAccess.ArgumentList.Arguments[0].Expression, out int cx)
            || !resolver.TryGetInt(elemAccess.ArgumentList.Arguments[1].Expression, out int cz))
        {
            return false;
        }

        chunk = new ChunkIndexModel(cx, cz);
        return true;
    }
}
