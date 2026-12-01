using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Serialization.Diagnostics;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parses canonical <c>World.csx</c> placement scripts (and best-effort hand-written fallbacks)
/// using <see cref="WorldPlacementCsxCodec"/> and <see cref="LiteralCsxValueResolver"/>.
/// </summary>
internal static class WorldCsxParser
{
    private abstract record PendingFactoryNode(string FactoryVarName);

    private sealed record PendingSplineFactory(string FactoryVarName, SplinePlacementNode Node)
        : PendingFactoryNode(FactoryVarName);

    private sealed record PendingJunctionFactory(string FactoryVarName, JunctionPlacementNode Node)
        : PendingFactoryNode(FactoryVarName);

    public static (ParsedWorldCsx? Result, IReadOnlyList<ParseDiagnostic> Diagnostics) Parse(
        string filePath,
        string sourceText,
        string relativePath = "World.csx")
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sourceText);

        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(filePath, sourceText);
        List<ParseDiagnostic> diagnostics = new(sliced.Diagnostics);

        if (!RoslynCsxHelpers.TryParseEditorGeneratedBlock(
            filePath,
            sliced,
            diagnostics,
            out SyntaxList<StatementSyntax> statements,
            out SyntaxToken closingToken,
            out IReadOnlyDictionary<int, CsxPreBuildBlock> preBuildByIndex))
        {
            return (null, diagnostics);
        }

        WorldPlacementDocument doc = new()
        {
            RelativePath = relativePath,
            UserCode = sliced.UserCode,
        };

        Dictionary<string, PendingFactoryNode> activeFactories = new(StringComparer.Ordinal);
        HashSet<string> declaredFactoryVars = new(StringComparer.Ordinal);
        HashSet<string> builtSplineKeys = new(StringComparer.Ordinal);
        HashSet<string> builtJunctionKeys = new(StringComparer.Ordinal);
        HashSet<string> usedNodeKeys = new(StringComparer.Ordinal);
        HashSet<string> usedVarNames = new(StringComparer.Ordinal);
        HashSet<int> boundPreBuildIndices = new();
        int propCounter = 0;

        foreach (StatementSyntax statement in statements)
        {
            List<int> attachedPreBuilds = RoslynCsxHelpers.ExtractPreBuildPlaceholderIndices(statement.GetLeadingTrivia());
            string? statementDisplayName = RoslynCsxHelpers.ExtractStatementDisplayName(statement);

            if (statement is EmptyStatementSyntax)
            {
                ReportOrphanPreBuilds(attachedPreBuilds, preBuildByIndex, filePath, diagnostics);
                continue;
            }

            if (statement is LocalDeclarationStatementSyntax localDecl)
            {
                ReportOrphanPreBuilds(attachedPreBuilds, preBuildByIndex, filePath, diagnostics);

                if (localDecl.Declaration.Variables.Count != 1
                    || localDecl.Declaration.Variables[0].Initializer?.Value is not ExpressionSyntax initExpr)
                {
                    diagnostics.Add(new ParseDiagnostic(
                        DiagnosticSeverity.Error,
                        filePath,
                        RoslynCsxHelpers.GetActualLine(sliced, statement),
                        RoslynCsxHelpers.GetColumn(statement),
                        "ローカル変数宣言は単一変数の初期化のみ許可されます。"));
                    continue;
                }

                string varName = localDecl.Declaration.Variables[0].Identifier.ValueText;
                if (!usedVarNames.Add(varName))
                {
                    diagnostics.Add(new ParseDiagnostic(
                        DiagnosticSeverity.Error,
                        filePath,
                        RoslynCsxHelpers.GetActualLine(sliced, localDecl),
                        RoslynCsxHelpers.GetColumn(localDecl),
                        $"変数 '{varName}' が再宣言されています (正規形は SSA 非再代入のみサポート)。"));
                    continue;
                }

                if (initExpr is InvocationExpressionSyntax createInv
                    && TryParseFactoryStart(createInv, varName, builtSplineKeys, builtJunctionKeys, out PendingFactoryNode? startedFactory))
                {
                    SetFactoryDisplayName(startedFactory!, statementDisplayName);
                    declaredFactoryVars.Add(varName);
                    activeFactories[varName] = startedFactory!;
                    continue;
                }

                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    RoslynCsxHelpers.GetActualLine(sliced, statement),
                    RoslynCsxHelpers.GetColumn(statement),
                    $"World.csx の <editor-generated> 内で解釈できない変数初期化です: {statement}"));
                continue;
            }

            if (statement is ExpressionStatementSyntax exprStmt)
            {
                if (exprStmt.Expression is InvocationExpressionSyntax buildInv
                    && TryParseBuildStatement(buildInv, activeFactories, out PendingFactoryNode? pendingFactory))
                {
                    string? preBuildCode = ResolvePreBuildForBuildStatement(
                        attachedPreBuilds,
                        preBuildByIndex,
                        boundPreBuildIndices,
                        filePath,
                        diagnostics);

                    SetFactoryDisplayName(pendingFactory!, statementDisplayName, onlyIfUnset: true);
                    string? rawKey = pendingFactory is PendingSplineFactory psRaw
                        ? psRaw.Node.Key
                        : ((PendingJunctionFactory)pendingFactory!).Node.Key;

                    if (string.IsNullOrWhiteSpace(rawKey))
                    {
                        diagnostics.Add(new ParseDiagnostic(
                            DiagnosticSeverity.Error,
                            filePath,
                            RoslynCsxHelpers.GetActualLine(sliced, exprStmt),
                            RoslynCsxHelpers.GetColumn(exprStmt),
                            "'.Build();' の前に '.Key = \"...\";' でキーを設定する必要があります。"));
                        activeFactories.Remove(pendingFactory!.FactoryVarName);
                        continue;
                    }

                    if (!usedNodeKeys.Add(rawKey))
                    {
                        diagnostics.Add(new ParseDiagnostic(
                            DiagnosticSeverity.Error,
                            filePath,
                            RoslynCsxHelpers.GetActualLine(sliced, exprStmt),
                            RoslynCsxHelpers.GetColumn(exprStmt),
                            $"ノードの Key '{rawKey}' が重複しています。"));
                        activeFactories.Remove(pendingFactory!.FactoryVarName);
                        continue;
                    }

                    if (pendingFactory is PendingSplineFactory ps)
                    {
                        ps.Node.Id = rawKey;
                        ps.Node.Key = rawKey;
                        ps.Node.PreBuildUserCode = preBuildCode;
                        builtSplineKeys.Add(rawKey);
                        doc.Splines.Add(ps.Node);
                        activeFactories.Remove(ps.FactoryVarName);
                        continue;
                    }

                    if (pendingFactory is PendingJunctionFactory pj)
                    {
                        pj.Node.Id = rawKey;
                        pj.Node.Key = rawKey;
                        pj.Node.PreBuildUserCode = preBuildCode;
                        builtJunctionKeys.Add(rawKey);
                        doc.Junctions.Add(pj.Node);
                        activeFactories.Remove(pj.FactoryVarName);
                        continue;
                    }
                }

                ReportOrphanPreBuilds(attachedPreBuilds, preBuildByIndex, filePath, diagnostics);

                if (exprStmt.Expression is AssignmentExpressionSyntax factoryAssign
                    && factoryAssign.IsKind(SyntaxKind.SimpleAssignmentExpression)
                    && factoryAssign.Left is IdentifierNameSyntax reassignTarget
                    && declaredFactoryVars.Contains(reassignTarget.Identifier.ValueText)
                    && factoryAssign.Right is InvocationExpressionSyntax reassignInv
                    && TryParseFactoryStart(
                        reassignInv,
                        reassignTarget.Identifier.ValueText,
                        builtSplineKeys,
                        builtJunctionKeys,
                        out PendingFactoryNode? reassignedFactory))
                {
                    string factoryName = reassignTarget.Identifier.ValueText;
                    if (activeFactories.ContainsKey(factoryName))
                    {
                        diagnostics.Add(new ParseDiagnostic(
                            DiagnosticSeverity.Error,
                            filePath,
                            RoslynCsxHelpers.GetActualLine(sliced, exprStmt),
                            RoslynCsxHelpers.GetColumn(exprStmt),
                            $"ファクトリ変数 '{factoryName}' に対して '.Build()' が呼ばれる前に再代入されました。"));
                        continue;
                    }

                    SetFactoryDisplayName(reassignedFactory!, statementDisplayName);
                    activeFactories[factoryName] = reassignedFactory!;
                    continue;
                }

                if (TryParseExpressionStatement(
                    exprStmt.Expression,
                    statementDisplayName,
                    doc,
                    activeFactories,
                    builtSplineKeys,
                    builtJunctionKeys,
                    ref propCounter))
                {
                    continue;
                }
            }
            else
            {
                ReportOrphanPreBuilds(attachedPreBuilds, preBuildByIndex, filePath, diagnostics);
            }

            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                RoslynCsxHelpers.GetActualLine(sliced, statement),
                RoslynCsxHelpers.GetColumn(statement),
                $"World.csx の <editor-generated> 内で許可されていないステートメントです: {statement}"));
        }

        List<int> eofPreBuilds = RoslynCsxHelpers.ExtractPreBuildPlaceholderIndices(closingToken.LeadingTrivia);
        ReportOrphanPreBuilds(eofPreBuilds, preBuildByIndex, filePath, diagnostics);

        foreach (KeyValuePair<int, CsxPreBuildBlock> kvp in preBuildByIndex)
        {
            if (!boundPreBuildIndices.Contains(kvp.Key))
            {
                bool alreadyReported = diagnostics.Any(d => d.Line == kvp.Value.MarkerStartLine && d.FilePath == filePath);
                if (!alreadyReported)
                {
                    diagnostics.Add(new ParseDiagnostic(
                        DiagnosticSeverity.Error,
                        filePath,
                        kvp.Value.MarkerStartLine,
                        1,
                        "'// <user-prebuild>' ブロックに対応する '.Build();' が見つかりません。"));
                }
            }
        }

        if (0 < activeFactories.Count)
        {
            foreach (PendingFactoryNode unbuilt in activeFactories.Values)
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    sliced.EditorGeneratedStartLine,
                    1,
                    $"ファクトリ変数 '{unbuilt.FactoryVarName}' に対して '.Build()' が呼ばれていません。"));
            }
        }

        if (RoslynCsxHelpers.HasError(diagnostics))
        {
            return (null, diagnostics);
        }

        return (new ParsedWorldCsx(doc, sliced.LoadDirectives), diagnostics);
    }

    public static void PopulateFallback(string sourceText, string relativePath, WorldPlacementDocument doc)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(doc);

        doc.RelativePath = relativePath;
        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText);
        SyntaxNode root = tree.GetRoot();
        HashSet<string> emptySet = new(StringComparer.Ordinal);
        int propCounter = 0;

        foreach (InvocationExpressionSyntax inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            (ExpressionSyntax rootReceiver, List<InvocationExpressionSyntax> calls) = RoslynCsxHelpers.UnwrapFluentChain(inv);
            if (calls.Count != 1)
            {
                continue;
            }

            if (rootReceiver is IdentifierNameSyntax rootGlobal)
            {
                WorldPlacementCsxCodec.TryParseGlobalInvocation(
                    rootGlobal.Identifier.ValueText,
                    calls[0],
                    LiteralCsxValueResolver.Instance,
                    doc,
                    (ExpressionSyntax expr, out PortReferenceModel? portRef) =>
                        TryParsePortReference(expr, emptySet, emptySet, out portRef));
                continue;
            }

            if (LiteralCsxValueResolver.Instance.TryParseChunksIndexer(rootReceiver, out ChunkIndexModel chunk))
            {
                InvocationExpressionSyntax call = calls[0];
                SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;
                if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
                    && (args.Count == 4 || args.Count == 7)
                    && RoslynCsxHelpers.TryGetString(args[0].Expression, out string modelKey)
                    && LiteralCsxValueResolver.Instance.TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
                {
                    propCounter++;
                    StatementSyntax? propStmt = inv.FirstAncestorOrSelf<StatementSyntax>();
                    string? propDisplayName = propStmt is null ? null : RoslynCsxHelpers.ExtractStatementDisplayName(propStmt);
                    doc.Props.Add(new ChunkPropPlacement($"prop_{propCounter:D3}", modelKey, chunk, pose, propDisplayName));
                }
            }
        }
    }

    private static string? ResolvePreBuildForBuildStatement(
        IReadOnlyList<int> attachedIndices,
        IReadOnlyDictionary<int, CsxPreBuildBlock> preBuildByIndex,
        HashSet<int> boundIndices,
        string filePath,
        List<ParseDiagnostic> diagnostics)
    {
        if (attachedIndices.Count == 0)
        {
            return null;
        }

        for (int i = 0; i < attachedIndices.Count - 1; i++)
        {
            if (preBuildByIndex.TryGetValue(attachedIndices[i], out CsxPreBuildBlock? extraBlock))
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    extraBlock.MarkerStartLine,
                    1,
                    "1 つの .Build() に対して複数の '// <user-prebuild>' ブロックが連続しています。"));
            }
        }

        int lastIdx = attachedIndices[^1];
        boundIndices.Add(lastIdx);
        return preBuildByIndex.TryGetValue(lastIdx, out CsxPreBuildBlock? boundBlock) ? boundBlock.RawContent : null;
    }

    private static void ReportOrphanPreBuilds(
        IReadOnlyList<int> attachedIndices,
        IReadOnlyDictionary<int, CsxPreBuildBlock> preBuildByIndex,
        string filePath,
        List<ParseDiagnostic> diagnostics)
    {
        foreach (int idx in attachedIndices)
        {
            if (preBuildByIndex.TryGetValue(idx, out CsxPreBuildBlock? block))
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    filePath,
                    block.MarkerStartLine,
                    1,
                    "'// <user-prebuild>' ブロックの直後には '<factory>.Build();' が必要です。"));
            }
        }
    }

    private static bool TryParseBuildStatement(
        InvocationExpressionSyntax invocation,
        IReadOnlyDictionary<string, PendingFactoryNode> activeFactories,
        out PendingFactoryNode? factory)
    {
        factory = null;
        if (invocation.Expression is not MemberAccessExpressionSyntax ma
            || ma.Name.Identifier.ValueText != CsxApiSymbols.Build
            || invocation.ArgumentList.Arguments.Count != 0
            || ma.Expression is not IdentifierNameSyntax ident)
        {
            return false;
        }

        return activeFactories.TryGetValue(ident.Identifier.ValueText, out factory);
    }

    private static bool TryParseNetworkNodeIndexer(ExpressionSyntax expr, out bool isJunction, out string nodeKey)
    {
        isJunction = false;
        nodeKey = string.Empty;

        if (expr is not ElementAccessExpressionSyntax elem
            || elem.ArgumentList.Arguments.Count != 1
            || !RoslynCsxHelpers.TryGetString(elem.ArgumentList.Arguments[0].Expression, out nodeKey)
            || elem.Expression is not MemberAccessExpressionSyntax ma
            || ma.Expression is not IdentifierNameSyntax netIdent
            || netIdent.Identifier.ValueText != CsxApiSymbols.Network)
        {
            return false;
        }

        string collName = ma.Name.Identifier.ValueText;
        if (collName == CsxApiSymbols.Splines)
        {
            isJunction = false;
            return true;
        }

        if (collName == CsxApiSymbols.Junctions)
        {
            isJunction = true;
            return true;
        }

        return false;
    }

    private static bool TryParseFactoryStart(
        InvocationExpressionSyntax inv,
        string factoryVarName,
        IReadOnlySet<string> builtSplineKeys,
        IReadOnlySet<string> builtJunctionKeys,
        out PendingFactoryNode? factory)
    {
        factory = null;
        if (inv.Expression is not MemberAccessExpressionSyntax ma)
        {
            return false;
        }

        string method = ma.Name.Identifier.ValueText;
        SeparatedSyntaxList<ArgumentSyntax> args = inv.ArgumentList.Arguments;

        if (method == CsxApiSymbols.BeginSpline
            && LiteralCsxValueResolver.Instance.TryParseChunksIndexer(ma.Expression, out ChunkIndexModel splineChunk))
        {
            if (!WorldPlacementCsxCodec.TryParseBeginSplineArgs(args, LiteralCsxValueResolver.Instance, out string? templateKey, out PoseDegreesModel pose))
            {
                return false;
            }

            SplinePlacementNode node = new()
            {
                Origin = SplineOriginModel.FromChunk(splineChunk, pose),
                TemplateKey = templateKey,
            };
            factory = new PendingSplineFactory(factoryVarName, node);
            return true;
        }

        if (method == CsxApiSymbols.IntoSpline && TryParseNetworkNodeIndexer(ma.Expression, out bool srcIsJunction, out string srcKey))
        {
            if (!srcIsJunction
                && args.Count == 1
                && builtSplineKeys.Contains(srcKey)
                && RoslynCsxHelpers.TryGetNullableString(args[0].Expression, out string? splineTpl1))
            {
                SplinePlacementNode node = new()
                {
                    Origin = SplineOriginModel.FromSpline(srcKey),
                    TemplateKey = splineTpl1,
                };
                factory = new PendingSplineFactory(factoryVarName, node);
                return true;
            }

            if (srcIsJunction
                && args.Count == 2
                && builtJunctionKeys.Contains(srcKey)
                && RoslynCsxHelpers.TryGetString(args[0].Expression, out string portKey)
                && RoslynCsxHelpers.TryGetNullableString(args[1].Expression, out string? splineTpl2))
            {
                SplinePlacementNode node = new()
                {
                    Origin = SplineOriginModel.FromJunction(srcKey, portKey),
                    TemplateKey = splineTpl2,
                };
                factory = new PendingSplineFactory(factoryVarName, node);
                return true;
            }
        }

        if (method == CsxApiSymbols.PutJunction
            && LiteralCsxValueResolver.Instance.TryParseChunksIndexer(ma.Expression, out ChunkIndexModel junChunk))
        {
            if ((args.Count != 4 && args.Count != 7)
                || !RoslynCsxHelpers.TryGetString(args[0].Expression, out string tplKey)
                || !LiteralCsxValueResolver.Instance.TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
            {
                return false;
            }

            JunctionPlacementNode node = new()
            {
                TemplateKey = tplKey,
                Origin = JunctionOriginModel.FromChunk(junChunk, pose),
            };
            factory = new PendingJunctionFactory(factoryVarName, node);
            return true;
        }

        if (method == CsxApiSymbols.IntoJunction && TryParseNetworkNodeIndexer(ma.Expression, out bool jSrcIsJunction, out string jSrcKey))
        {
            if (!jSrcIsJunction
                && args.Count == 2
                && builtSplineKeys.Contains(jSrcKey)
                && RoslynCsxHelpers.TryGetString(args[0].Expression, out string tplKey1)
                && RoslynCsxHelpers.TryGetString(args[1].Expression, out string targetPortKey1))
            {
                JunctionPlacementNode node = new()
                {
                    TemplateKey = tplKey1,
                    Origin = JunctionOriginModel.FromSpline(jSrcKey, targetPortKey1),
                };
                factory = new PendingJunctionFactory(factoryVarName, node);
                return true;
            }

            if (jSrcIsJunction
                && args.Count == 3
                && builtJunctionKeys.Contains(jSrcKey)
                && RoslynCsxHelpers.TryGetString(args[0].Expression, out string srcPortKey)
                && RoslynCsxHelpers.TryGetString(args[1].Expression, out string tplKey2)
                && RoslynCsxHelpers.TryGetString(args[2].Expression, out string targetPortKey2))
            {
                JunctionPlacementNode node = new()
                {
                    TemplateKey = tplKey2,
                    Origin = JunctionOriginModel.FromJunction(jSrcKey, srcPortKey, targetPortKey2),
                };
                factory = new PendingJunctionFactory(factoryVarName, node);
                return true;
            }
        }

        return false;
    }

    private static void SetFactoryDisplayName(PendingFactoryNode factory, string? displayName, bool onlyIfUnset = false)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return;
        }

        if (factory is PendingSplineFactory ps)
        {
            if (!onlyIfUnset || string.IsNullOrWhiteSpace(ps.Node.DisplayName))
            {
                ps.Node.DisplayName = displayName;
            }
        }
        else if (factory is PendingJunctionFactory pj)
        {
            if (!onlyIfUnset || string.IsNullOrWhiteSpace(pj.Node.DisplayName))
            {
                pj.Node.DisplayName = displayName;
            }
        }
    }

    private static bool TryParseExpressionStatement(
        ExpressionSyntax expr,
        string? displayName,
        WorldPlacementDocument doc,
        IReadOnlyDictionary<string, PendingFactoryNode> activeFactories,
        IReadOnlySet<string> builtSplineKeys,
        IReadOnlySet<string> builtJunctionKeys,
        ref int propCounter)
    {
        if (expr is AssignmentExpressionSyntax assign
            && assign.IsKind(SyntaxKind.SimpleAssignmentExpression)
            && assign.Left is MemberAccessExpressionSyntax leftMa
            && leftMa.Name.Identifier.ValueText == CsxApiSymbols.Key
            && leftMa.Expression is IdentifierNameSyntax targetVar
            && activeFactories.TryGetValue(targetVar.Identifier.ValueText, out PendingFactoryNode? factory)
            && RoslynCsxHelpers.TryGetNullableString(assign.Right, out string? assignedKey))
        {
            if (factory is PendingSplineFactory ps)
            {
                ps.Node.Key = assignedKey;
                return true;
            }

            if (factory is PendingJunctionFactory pj)
            {
                pj.Node.Key = assignedKey;
                return true;
            }
        }

        if (expr is not InvocationExpressionSyntax inv)
        {
            return false;
        }

        (ExpressionSyntax rootReceiver, List<InvocationExpressionSyntax> calls) = RoslynCsxHelpers.UnwrapFluentChain(inv);
        if (calls.Count == 0)
        {
            return false;
        }

        if (calls.Count == 1
            && rootReceiver is IdentifierNameSyntax rootGlobal
            && WorldPlacementCsxCodec.TryParseGlobalInvocation(
                rootGlobal.Identifier.ValueText,
                calls[0],
                LiteralCsxValueResolver.Instance,
                doc,
                (ExpressionSyntax portExpr, out PortReferenceModel? portRef) =>
                    TryParsePortReference(portExpr, builtSplineKeys, builtJunctionKeys, out portRef)))
        {
            return true;
        }

        if (calls.Count == 1 && LiteralCsxValueResolver.Instance.TryParseChunksIndexer(rootReceiver, out ChunkIndexModel chunk))
        {
            InvocationExpressionSyntax call = calls[0];
            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;
            if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
                && (args.Count == 4 || args.Count == 7)
                && RoslynCsxHelpers.TryGetString(args[0].Expression, out string modelKey)
                && LiteralCsxValueResolver.Instance.TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
            {
                propCounter++;
                doc.Props.Add(new ChunkPropPlacement($"prop_{propCounter:D3}", modelKey, chunk, pose, displayName));
                return true;
            }

            return false;
        }

        if (rootReceiver is IdentifierNameSyntax factoryIdent
            && activeFactories.TryGetValue(factoryIdent.Identifier.ValueText, out PendingFactoryNode? fNode))
        {
            if (fNode is PendingSplineFactory psf && calls.Count == 1)
            {
                return WorldPlacementCsxCodec.TryApplySplineFactorySingleCall(
                    calls[0],
                    LiteralCsxValueResolver.Instance,
                    anchorAliases: null,
                    (ExpressionSyntax portExpr, out PortReferenceModel? portRef) =>
                        TryParsePortReference(portExpr, builtSplineKeys, builtJunctionKeys, out portRef),
                    psf.Node);
            }

            if (fNode is PendingJunctionFactory pjf && calls.Count == 1)
            {
                return WorldPlacementCsxCodec.TryApplyJunctionFactorySingleCall(calls[0], LiteralCsxValueResolver.Instance, pjf.Node);
            }

            return false;
        }

        if (rootReceiver is MemberAccessExpressionSyntax timelineAccess
            && timelineAccess.Expression is IdentifierNameSyntax tlSplineIdent
            && activeFactories.TryGetValue(tlSplineIdent.Identifier.ValueText, out PendingFactoryNode? tlFactory)
            && tlFactory is PendingSplineFactory tlSpline)
        {
            string tlName = timelineAccess.Name.Identifier.ValueText;
            if (tlName == CsxApiSymbols.Curves)
            {
                return WorldPlacementCsxCodec.TryApplySplineCurveCalls(calls, LiteralCsxValueResolver.Instance, tlSpline.Node);
            }

            if (tlName == CsxApiSymbols.Gradients)
            {
                return WorldPlacementCsxCodec.TryApplySplineGradientCalls(calls, LiteralCsxValueResolver.Instance, tlSpline.Node);
            }

            if (tlName == CsxApiSymbols.Cants)
            {
                return WorldPlacementCsxCodec.TryApplySplineCantCalls(calls, LiteralCsxValueResolver.Instance, tlSpline.Node);
            }

            return false;
        }

        if (rootReceiver is ElementAccessExpressionSyntax elementOverride
            && elementOverride.ArgumentList.Arguments.Count == 1
            && RoslynCsxHelpers.TryGetString(elementOverride.ArgumentList.Arguments[0].Expression, out string subKey)
            && elementOverride.Expression is MemberAccessExpressionSyntax collectionAccess
            && collectionAccess.Expression is IdentifierNameSyntax jFactoryIdent
            && activeFactories.TryGetValue(jFactoryIdent.Identifier.ValueText, out PendingFactoryNode? jNode)
            && jNode is PendingJunctionFactory pJunction)
        {
            string collName = collectionAccess.Name.Identifier.ValueText;
            if (collName == CsxApiSymbols.Paths)
            {
                return ApplyJunctionPathOverrideCalls(subKey, calls, pJunction.Node);
            }

            if (collName == CsxApiSymbols.Curves)
            {
                return ApplyJunctionCurveOverrideCalls(subKey, calls, pJunction.Node);
            }
        }

        return false;
    }

    private static bool TryParsePortReference(
        ExpressionSyntax expr,
        IReadOnlySet<string> builtSplineKeys,
        IReadOnlySet<string> builtJunctionKeys,
        out PortReferenceModel? portRef)
    {
        portRef = null;

        if (expr is MemberAccessExpressionSyntax ma
            && TryParseNetworkNodeIndexer(ma.Expression, out bool sIsJunction, out string splineKey)
            && !sIsJunction
            && builtSplineKeys.Contains(splineKey))
        {
            string prop = ma.Name.Identifier.ValueText;
            if (prop == CsxApiSymbols.Inlet)
            {
                portRef = new PortReferenceModel(splineKey, PortTargetKind.SplineInlet);
                return true;
            }

            if (prop == CsxApiSymbols.Outlet)
            {
                portRef = new PortReferenceModel(splineKey, PortTargetKind.SplineOutlet);
                return true;
            }
        }

        if (expr is ElementAccessExpressionSyntax elem
            && elem.ArgumentList.Arguments.Count == 1
            && RoslynCsxHelpers.TryGetString(elem.ArgumentList.Arguments[0].Expression, out string portKey)
            && elem.Expression is MemberAccessExpressionSyntax portsAccess
            && portsAccess.Name.Identifier.ValueText == CsxApiSymbols.Ports
            && portsAccess.Expression is MemberAccessExpressionSyntax junctionProp
            && junctionProp.Name.Identifier.ValueText == CsxApiSymbols.Junction
            && TryParseNetworkNodeIndexer(junctionProp.Expression, out bool jIsJunction, out string junctionKey)
            && jIsJunction
            && builtJunctionKeys.Contains(junctionKey))
        {
            portRef = new PortReferenceModel(junctionKey, PortTargetKind.JunctionPort, portKey);
            return true;
        }

        return false;
    }

    private static bool ApplyJunctionPathOverrideCalls(
        string pathKey,
        IReadOnlyList<InvocationExpressionSyntax> calls,
        JunctionPlacementNode node)
    {
        JunctionPathOverrideModel? ov = node.PathOverrides.FirstOrDefault(p => string.Equals(p.PathKey, pathKey, StringComparison.Ordinal));
        if (ov is null)
        {
            ov = new JunctionPathOverrideModel { PathKey = pathKey };
            node.PathOverrides.Add(ov);
        }

        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (method == CsxApiSymbols.TrafficDensity && args.Count == 1
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double factor))
            {
                ov.TrafficDensityFactor = factor;
                continue;
            }

            if (method == CsxApiSymbols.PutProp && CurveRuleCsxCodec.TryParseCurveProp(args, out CurvePropPlacementRule? prop))
            {
                ov.Props.Add(prop!);
                continue;
            }

            if (method == CsxApiSymbols.PutExtrusion && CurveRuleCsxCodec.TryParseCurveExtrusion(args, out CurveExtrusionPlacementRule? ext))
            {
                ov.Extrusions.Add(ext!);
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool ApplyJunctionCurveOverrideCalls(
        string curveKey,
        IReadOnlyList<InvocationExpressionSyntax> calls,
        JunctionPlacementNode node)
    {
        JunctionCurveOverrideModel? ov = node.CurveOverrides.FirstOrDefault(c => string.Equals(c.CurveKey, curveKey, StringComparison.Ordinal));
        if (ov is null)
        {
            ov = new JunctionCurveOverrideModel { CurveKey = curveKey };
            node.CurveOverrides.Add(ov);
        }

        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (method == CsxApiSymbols.PutProp && CurveRuleCsxCodec.TryParseCurveProp(args, out CurvePropPlacementRule? prop))
            {
                ov.Props.Add(prop!);
                continue;
            }

            if (method == CsxApiSymbols.PutExtrusion && CurveRuleCsxCodec.TryParseCurveExtrusion(args, out CurveExtrusionPlacementRule? ext))
            {
                ov.Extrusions.Add(ext!);
                continue;
            }

            return false;
        }

        return true;
    }
}
