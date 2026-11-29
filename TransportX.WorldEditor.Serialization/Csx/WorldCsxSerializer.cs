using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Serialization.Diagnostics;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parsed representation of <c>World.csx</c> including raw <c>#load</c> directives before
/// classification into Init / Template / Extra scripts by <see cref="Storage.WorldProjectStorage"/>.
/// </summary>
public sealed record ParsedWorldCsx(
    WorldPlacementDocument Document,
    IReadOnlyList<string> LoadDirectives);

/// <summary>
/// Parses and generates the canonical <c>World.csx</c> placement script using Roslyn ASTs,
/// topological ordering, reusable factory variables (<c>fSpline</c> / <c>fJunction</c>),
/// SSA-style built node variables, and id-less <c>// &lt;user-prebuild&gt;</c> blocks.
/// </summary>
public static class WorldCsxSerializer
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
        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>(sliced.Diagnostics);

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

        WorldPlacementDocument doc = new WorldPlacementDocument
        {
            RelativePath = relativePath,
            UserCode = sliced.UserCode,
        };

        Dictionary<string, PendingFactoryNode> activeFactories = new Dictionary<string, PendingFactoryNode>(StringComparer.Ordinal);
        HashSet<string> declaredFactoryVars = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> builtSplineKeys = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> builtJunctionKeys = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> usedNodeKeys = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> usedVarNames = new HashSet<string>(StringComparer.Ordinal);
        HashSet<int> boundPreBuildIndices = new HashSet<int>();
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

    /// <summary>
    /// Best-effort extraction of camera, lighting, environment, background, and static chunk props
    /// from hand-written <c>World.csx</c> scripts without <c>&lt;editor-generated&gt;</c> markers.
    /// </summary>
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
                TryParseGlobalInvocation(rootGlobal.Identifier.ValueText, calls[0], doc, emptySet, emptySet);
                continue;
            }

            if (TryParseChunksIndexer(rootReceiver, out ChunkIndexModel chunk))
            {
                InvocationExpressionSyntax call = calls[0];
                SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;
                if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
                    && (args.Count == 4 || args.Count == 7)
                    && RoslynCsxHelpers.TryGetString(args[0].Expression, out string modelKey)
                    && TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
                {
                    propCounter++;
                    StatementSyntax? propStmt = inv.FirstAncestorOrSelf<StatementSyntax>();
                    string? propDisplayName = propStmt is null ? null : RoslynCsxHelpers.ExtractStatementDisplayName(propStmt);
                    doc.Props.Add(new ChunkPropPlacement($"prop_{propCounter:D3}", modelKey, chunk, pose, propDisplayName));
                }
            }
        }
    }

    public static string Generate(
        WorldPlacementDocument document,
        IEnumerable<string> templateLoadPaths,
        string editorCsxLoadPath = "__Editor.csx",
        string initLoadPath = "Init.csx")
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(templateLoadPaths);

        List<string> loads = new List<string>();
        HashSet<string> seenLoads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddLoad(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seenLoads.Add(path.Replace('\\', '/')))
            {
                loads.Add(path.Replace('\\', '/'));
            }
        }

        AddLoad(editorCsxLoadPath);
        AddLoad(initLoadPath);
        foreach (string templatePath in templateLoadPaths)
        {
            AddLoad(templatePath);
        }

        foreach (string extra in document.ExtraLoadScripts)
        {
            AddLoad(extra);
        }

        CsxCodeWriter writer = new();

        WorldPoseDegreesModel cam = document.Camera.Pose;
        writer.AppendCall(
            CsxApiSymbols.Camera,
            CsxApiSymbols.Locate,
            CsxCodeWriter.FormatInt(cam.Chunk.X),
            CsxCodeWriter.FormatInt(cam.Chunk.Z),
            CsxCodeWriter.FormatPoseArgs(cam.LocalPose));

        if (document.Avatar is not null && !string.IsNullOrEmpty(document.Avatar.XmlPath))
        {
            writer.AppendCall(CsxApiSymbols.Avatar, CsxApiSymbols.Load, CsxCodeWriter.FormatString(document.Avatar.XmlPath));
            if (document.Avatar.InitialPose.HasValue)
            {
                WorldPoseDegreesModel ap = document.Avatar.InitialPose.Value;
                writer.AppendCall(
                    CsxApiSymbols.Avatar,
                    CsxApiSymbols.Locate,
                    CsxCodeWriter.FormatInt(ap.Chunk.X),
                    CsxCodeWriter.FormatInt(ap.Chunk.Z),
                    CsxCodeWriter.FormatPoseArgs(ap.LocalPose));
            }
        }

        if (!string.IsNullOrEmpty(document.EnvironmentPath))
        {
            writer.AppendCall(CsxApiSymbols.Environment, CsxApiSymbols.SetDefault, CsxCodeWriter.FormatString(document.EnvironmentPath));
        }

        DirectionalLightModel light = document.DirectionalLight;
        writer.AppendCall(CsxApiSymbols.DirectionalLight, CsxApiSymbols.SetColor, CsxCodeWriter.FormatString(light.ColorHex));
        writer.AppendCall(
            CsxApiSymbols.DirectionalLight,
            CsxApiSymbols.SetDirection,
            CsxCodeWriter.FormatNumber(light.DirectionX),
            CsxCodeWriter.FormatNumber(light.DirectionY),
            CsxCodeWriter.FormatNumber(light.DirectionZ));
        writer.AppendCall(CsxApiSymbols.DirectionalLight, CsxApiSymbols.SetIntensity, CsxCodeWriter.FormatNumber(light.Intensity));

        foreach (string bg in document.BackgroundModels)
        {
            writer.AppendCall(CsxApiSymbols.Background, CsxApiSymbols.Add, CsxCodeWriter.FormatString(bg));
        }

        if (0 < document.Props.Count)
        {
            writer.AppendBlankLine();
            foreach (ChunkPropPlacement prop in document.Props)
            {
                writer.AppendDisplayDirective(prop.DisplayName);
                writer.AppendCall(
                    CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(prop.Chunk.X), CsxCodeWriter.FormatInt(prop.Chunk.Z)),
                    CsxApiSymbols.PutProp,
                    CsxCodeWriter.FormatString(prop.ModelKey),
                    CsxCodeWriter.FormatPoseArgs(prop.Pose));
            }
        }

        Dictionary<string, SplinePlacementNode> splineById = document.Splines.ToDictionary(s => s.Id, StringComparer.Ordinal);
        Dictionary<string, JunctionPlacementNode> junctionById = document.Junctions.ToDictionary(j => j.Id, StringComparer.Ordinal);
        NetworkTopologicalSortResult sort = NetworkTopologicalSorter.Sort(document);

        List<NetworkNodeRef> ordered = new(sort.OrderedNodes);
        HashSet<string> emittedIds = new(ordered.Select(n => n.Id), StringComparer.Ordinal);
        foreach (SplinePlacementNode s in document.Splines)
        {
            if (emittedIds.Add(s.Id))
            {
                ordered.Add(new NetworkNodeRef(false, s.Id));
            }
        }

        foreach (JunctionPlacementNode j in document.Junctions)
        {
            if (emittedIds.Add(j.Id))
            {
                ordered.Add(new NetworkNodeRef(true, j.Id));
            }
        }

        HashSet<string> declaredAnchors = new(StringComparer.Ordinal);
        Dictionary<string, string> splineKeyById = new(StringComparer.Ordinal);
        Dictionary<string, string> junctionKeyById = new(StringComparer.Ordinal);

        foreach (SplinePlacementNode s in document.Splines)
        {
            splineKeyById[s.Id] = !string.IsNullOrWhiteSpace(s.Key) ? s.Key : s.Id;
        }

        foreach (JunctionPlacementNode j in document.Junctions)
        {
            junctionKeyById[j.Id] = !string.IsNullOrWhiteSpace(j.Key) ? j.Key : j.Id;
        }

        bool declaredSplineFactory = false;
        bool declaredJunctionFactory = false;

        foreach (NetworkNodeRef item in ordered)
        {
            writer.AppendBlankLine();
            if (!item.IsJunction)
            {
                SplinePlacementNode spline = splineById[item.Id];
                string effectiveKey = splineKeyById[spline.Id];
                bool declareFactory = !declaredSplineFactory;
                declaredSplineFactory = true;
                EmitSplineNode(writer, spline, CsxApiSymbols.SplineFactoryVar, declareFactory, effectiveKey, splineKeyById, junctionKeyById, declaredAnchors);
            }
            else
            {
                JunctionPlacementNode junction = junctionById[item.Id];
                string effectiveKey = junctionKeyById[junction.Id];
                bool declareFactory = !declaredJunctionFactory;
                declaredJunctionFactory = true;
                EmitJunctionNode(writer, junction, CsxApiSymbols.JunctionFactoryVar, declareFactory, effectiveKey, splineKeyById, junctionKeyById);
            }
        }

        if (0 < document.Connections.Count)
        {
            writer.AppendBlankLine();
            foreach (ExplicitPortConnection conn in document.Connections)
            {
                writer.AppendCall(
                    CsxApiSymbols.Network,
                    CsxApiSymbols.Connect,
                    FormatPortReference(conn.From, splineKeyById, junctionKeyById),
                    FormatPortReference(conn.To, splineKeyById, junctionKeyById));
            }
        }

        return RoslynCsxHelpers.WrapCanonicalCsxFile(loads, writer.ToCode(), document.UserCode);
    }

    private static void EmitSplineNode(
        CsxCodeWriter writer,
        SplinePlacementNode spline,
        string factoryVar,
        bool declareFactory,
        string effectiveKey,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys,
        HashSet<string> declaredAnchors)
    {
        writer.AppendDisplayDirective(spline.DisplayName);

        string originExpr = spline.Origin.Kind switch
        {
            SplineOriginKind.ChunkPose => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(spline.Origin.Chunk.X), CsxCodeWriter.FormatInt(spline.Origin.Chunk.Z)),
                CsxApiSymbols.BeginSpline,
                CsxCodeWriter.FormatNullableString(spline.TemplateKey),
                CsxCodeWriter.FormatPoseArgs(spline.Origin.Pose)),

            SplineOriginKind.FromSplineOutlet => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkSplinesPath,
                    CsxCodeWriter.FormatString(splineKeys.TryGetValue(spline.Origin.SourceNodeId ?? string.Empty, out string? sv)
                        ? sv
                        : (spline.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoSpline,
                CsxCodeWriter.FormatNullableString(spline.TemplateKey)),

            SplineOriginKind.FromJunctionPort => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkJunctionsPath,
                    CsxCodeWriter.FormatString(junctionKeys.TryGetValue(spline.Origin.SourceNodeId ?? string.Empty, out string? jv)
                        ? jv
                        : (spline.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoSpline,
                CsxCodeWriter.FormatString(spline.Origin.SourcePortKey ?? string.Empty),
                CsxCodeWriter.FormatNullableString(spline.TemplateKey)),

            _ => throw new ArgumentOutOfRangeException(nameof(spline), spline.Origin.Kind, "未対応のスプライン起点種別です。"),
        };

        writer.AppendVarOrAssign(declareFactory, factoryVar, originExpr);
        writer.AppendAssignment($"{factoryVar}.{CsxApiSymbols.Key}", CsxCodeWriter.FormatString(effectiveKey));

        if (0 < spline.Curves.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Curves}");
            foreach (SplineCurveSegment seg in spline.Curves)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineCurveSegmentKind.Straight)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else
                {
                    string valStr = CsxCodeWriter.FormatNumber(seg.Value);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, valStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, valStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (0 < spline.Gradients.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Gradients}");
            foreach (SplineGradientSegment seg in spline.Gradients)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineGradientSegmentKind.Constant)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else
                {
                    string deltaStr = CsxCodeWriter.FormatNumber(seg.Delta);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, deltaStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, deltaStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (0 < spline.Cants.Count)
        {
            writer.BeginFluentChain($"{factoryVar}.{CsxApiSymbols.Cants}");
            foreach (SplineCantSegment seg in spline.Cants)
            {
                string method = CsxApiSymbols.GetMethodName(seg.Kind);
                bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
                string lenStr = CsxCodeWriter.FormatNumber(seg.Length);
                if (seg.Kind == SplineCantSegmentKind.Constant)
                {
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, lenStr);
                    }
                }
                else if (seg.Kind == SplineCantSegmentKind.TransitionToHeight)
                {
                    string targetStr = CsxCodeWriter.FormatNumber(seg.Target);
                    string gaugeStr = CsxCodeWriter.FormatNumber(seg.Gauge);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, targetStr, gaugeStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, targetStr, gaugeStr, lenStr);
                    }
                }
                else
                {
                    string targetStr = CsxCodeWriter.FormatNumber(seg.Target);
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, targetStr, lenStr, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, targetStr, lenStr);
                    }
                }
            }

            writer.EndStatement();
        }

        if (spline.ConnectBezier is not null)
        {
            SplineConnectBezierModel cb = spline.ConnectBezier;
            string portExpr = FormatPortReference(cb.TargetPort, splineKeys, junctionKeys);
            bool hasAnchor = !string.IsNullOrEmpty(cb.OutputAnchorId);
            bool hasScale = cb.HandleScale != 0.5;
            if (hasAnchor && hasScale)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatOutAnchor(cb.OutputAnchorId!, declaredAnchors), CsxCodeWriter.FormatNumber(cb.HandleScale));
            }
            else if (hasAnchor)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatOutAnchor(cb.OutputAnchorId!, declaredAnchors));
            }
            else if (hasScale)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr, CsxCodeWriter.FormatNumber(cb.HandleScale));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.ConnectBezier, portExpr);
            }
        }

        foreach (SplineSkipRule skip in spline.ExtrusionSkips)
        {
            EmitSkip(writer, factoryVar, CsxApiSymbols.SkipExtrusion, skip);
        }

        foreach (SplineSkipRule skip in spline.PropSkips)
        {
            EmitSkip(writer, factoryVar, CsxApiSymbols.SkipProp, skip);
        }

        foreach (CurveExtrusionPlacementRule ext in spline.Extrusions)
        {
            writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, factoryVar, ext));
        }

        foreach (SplineInstancePropRule prop in spline.Props)
        {
            EmitSplineProp(writer, factoryVar, prop);
        }

        EmitPreBuildAndBuild(writer, spline.PreBuildUserCode, factoryVar);
    }

    private static void EmitSplineProp(CsxCodeWriter writer, string factoryVar, SplineInstancePropRule prop)
    {
        string modelsArg = CsxCodeWriter.FormatStringArray(prop.ModelKeys);
        string poseArg = CsxCodeWriter.FormatPoseArgs(prop.Pose);
        string fromArg = DistanceExprCodec.Format(prop.From);
        string spanArg = CsxCodeWriter.FormatNumber(prop.Span);
        string intervalArg = CsxCodeWriter.FormatNumber(prop.Interval);
        bool hasCount = prop.Count < int.MaxValue;

        if (prop.Key is null)
        {
            if (hasCount)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, modelsArg, poseArg, fromArg, spanArg, intervalArg, CsxCodeWriter.FormatInt(prop.Count));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, modelsArg, poseArg, fromArg, spanArg, intervalArg);
            }
        }
        else
        {
            string keyArg = CsxCodeWriter.FormatString(prop.Key);
            if (hasCount)
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, keyArg, modelsArg, poseArg, fromArg, spanArg, intervalArg, CsxCodeWriter.FormatInt(prop.Count));
            }
            else
            {
                writer.AppendCall(factoryVar, CsxApiSymbols.PutProp, keyArg, modelsArg, poseArg, fromArg, spanArg, intervalArg);
            }
        }
    }

    private static void EmitJunctionNode(
        CsxCodeWriter writer,
        JunctionPlacementNode junction,
        string factoryVar,
        bool declareFactory,
        string effectiveKey,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys)
    {
        writer.AppendDisplayDirective(junction.DisplayName);

        string originExpr = junction.Origin.Kind switch
        {
            JunctionOriginKind.ChunkPose => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(CsxApiSymbols.Chunks, CsxCodeWriter.FormatInt(junction.Origin.Chunk.X), CsxCodeWriter.FormatInt(junction.Origin.Chunk.Z)),
                CsxApiSymbols.PutJunction,
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatPoseArgs(junction.Origin.Pose)),

            JunctionOriginKind.FromSplineOutlet => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkSplinesPath,
                    CsxCodeWriter.FormatString(splineKeys.TryGetValue(junction.Origin.SourceNodeId ?? string.Empty, out string? sv)
                        ? sv
                        : (junction.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoJunction,
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatString(junction.Origin.TargetPortKey ?? string.Empty)),

            JunctionOriginKind.FromJunctionPort => CsxCodeWriter.FormatCallExpr(
                CsxCodeWriter.FormatIndexer(
                    CsxApiSymbols.NetworkJunctionsPath,
                    CsxCodeWriter.FormatString(junctionKeys.TryGetValue(junction.Origin.SourceNodeId ?? string.Empty, out string? jv)
                        ? jv
                        : (junction.Origin.SourceNodeId ?? string.Empty))),
                CsxApiSymbols.IntoJunction,
                CsxCodeWriter.FormatString(junction.Origin.SourcePortKey ?? string.Empty),
                CsxCodeWriter.FormatString(junction.TemplateKey),
                CsxCodeWriter.FormatString(junction.Origin.TargetPortKey ?? string.Empty)),

            _ => throw new ArgumentOutOfRangeException(nameof(junction), junction.Origin.Kind, "未対応のジャンクション起点種別です。"),
        };

        writer.AppendVarOrAssign(declareFactory, factoryVar, originExpr);
        writer.AppendAssignment($"{factoryVar}.{CsxApiSymbols.Key}", CsxCodeWriter.FormatString(effectiveKey));

        foreach (JunctionStaticPropPlacement prop in junction.Props)
        {
            writer.AppendCall(
                factoryVar,
                CsxApiSymbols.PutProp,
                CsxCodeWriter.FormatString(prop.ModelKey),
                CsxCodeWriter.FormatPoseArgs(prop.Pose));
        }

        foreach (JunctionPathOverrideModel pathOverride in junction.PathOverrides)
        {
            string targetExpr = CsxCodeWriter.FormatIndexer($"{factoryVar}.{CsxApiSymbols.Paths}", CsxCodeWriter.FormatString(pathOverride.PathKey));
            if (pathOverride.TrafficDensityFactor.HasValue)
            {
                writer.AppendCall(targetExpr, CsxApiSymbols.TrafficDensity, CsxCodeWriter.FormatNumber(pathOverride.TrafficDensityFactor.Value));
            }

            foreach (CurveExtrusionPlacementRule ext in pathOverride.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, targetExpr, ext));
            }

            foreach (CurvePropPlacementRule prop in pathOverride.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, targetExpr, prop));
            }
        }

        foreach (JunctionCurveOverrideModel curveOverride in junction.CurveOverrides)
        {
            string targetExpr = CsxCodeWriter.FormatIndexer($"{factoryVar}.{CsxApiSymbols.Curves}", CsxCodeWriter.FormatString(curveOverride.CurveKey));
            foreach (CurveExtrusionPlacementRule ext in curveOverride.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, targetExpr, ext));
            }

            foreach (CurvePropPlacementRule prop in curveOverride.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, targetExpr, prop));
            }
        }

        EmitPreBuildAndBuild(writer, junction.PreBuildUserCode, factoryVar);
    }

    private static void EmitPreBuildAndBuild(CsxCodeWriter writer, string? preBuildCode, string factoryVar)
    {
        writer.AppendPreBuildBlock(preBuildCode);
        writer.AppendCall(factoryVar, CsxApiSymbols.Build);
    }

    private static void EmitSkip(CsxCodeWriter writer, string factoryVar, string method, SplineSkipRule skip)
    {
        string keyArg = CsxCodeWriter.FormatString(skip.Key);
        if (skip.From.HasValue && skip.To.HasValue)
        {
            writer.AppendCall(factoryVar, method, keyArg, DistanceExprCodec.Format(skip.From.Value), DistanceExprCodec.Format(skip.To.Value));
        }
        else
        {
            writer.AppendCall(factoryVar, method, keyArg);
        }
    }

    private static string FormatPortReference(
        PortReferenceModel portRef,
        IReadOnlyDictionary<string, string> splineKeys,
        IReadOnlyDictionary<string, string> junctionKeys)
    {
        if (portRef.Kind == PortTargetKind.SplineInlet || portRef.Kind == PortTargetKind.SplineOutlet)
        {
            string sKey = splineKeys.TryGetValue(portRef.ElementId, out string? resolved)
                ? resolved
                : portRef.ElementId;
            string sExpr = CsxCodeWriter.FormatIndexer(CsxApiSymbols.NetworkSplinesPath, CsxCodeWriter.FormatString(sKey));
            string endProp = portRef.Kind == PortTargetKind.SplineInlet ? CsxApiSymbols.Inlet : CsxApiSymbols.Outlet;
            return $"{sExpr}.{endProp}";
        }

        string jKey = junctionKeys.TryGetValue(portRef.ElementId, out string? jResolved)
            ? jResolved
            : portRef.ElementId;
        string jExpr = CsxCodeWriter.FormatIndexer(CsxApiSymbols.NetworkJunctionsPath, CsxCodeWriter.FormatString(jKey));
        return CsxCodeWriter.FormatIndexer($"{jExpr}.{CsxApiSymbols.Junction}.{CsxApiSymbols.Ports}", CsxCodeWriter.FormatString(portRef.PortKey ?? string.Empty));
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

        if (method == CsxApiSymbols.BeginSpline && TryParseChunksIndexer(ma.Expression, out ChunkIndexModel splineChunk))
        {
            if (!TryParseBeginSplineArgs(args, out string? templateKey, out PoseDegreesModel pose))
            {
                return false;
            }

            SplinePlacementNode node = new SplinePlacementNode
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
                SplinePlacementNode node = new SplinePlacementNode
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
                SplinePlacementNode node = new SplinePlacementNode
                {
                    Origin = SplineOriginModel.FromJunction(srcKey, portKey),
                    TemplateKey = splineTpl2,
                };
                factory = new PendingSplineFactory(factoryVarName, node);
                return true;
            }
        }

        if (method == CsxApiSymbols.PutJunction && TryParseChunksIndexer(ma.Expression, out ChunkIndexModel junChunk))
        {
            if ((args.Count != 4 && args.Count != 7)
                || !RoslynCsxHelpers.TryGetString(args[0].Expression, out string tplKey)
                || !TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
            {
                return false;
            }

            JunctionPlacementNode node = new JunctionPlacementNode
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
                JunctionPlacementNode node = new JunctionPlacementNode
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
                JunctionPlacementNode node = new JunctionPlacementNode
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

    private static bool TryParseBeginSplineArgs(
        SeparatedSyntaxList<ArgumentSyntax> args,
        out string? templateKey,
        out PoseDegreesModel pose)
    {
        templateKey = null;
        pose = PoseDegreesModel.Identity;

        if (args.Count == 3 || args.Count == 6)
        {
            return TryReadPose3Or6(args, 0, out pose);
        }

        if ((args.Count == 4 || args.Count == 7)
            && RoslynCsxHelpers.TryGetNullableString(args[0].Expression, out templateKey))
        {
            return TryReadPose3Or6(args, 1, out pose);
        }

        return false;
    }

    private static bool TryReadPose3Or6(SeparatedSyntaxList<ArgumentSyntax> args, int startIdx, out PoseDegreesModel pose)
    {
        pose = PoseDegreesModel.Identity;
        int rem = args.Count - startIdx;
        if (rem != 3 && rem != 6)
        {
            return false;
        }

        if (!RoslynCsxHelpers.TryGetDouble(args[startIdx].Expression, out double x)
            || !RoslynCsxHelpers.TryGetDouble(args[startIdx + 1].Expression, out double y)
            || !RoslynCsxHelpers.TryGetDouble(args[startIdx + 2].Expression, out double z))
        {
            return false;
        }

        double rx = 0.0;
        double ry = 0.0;
        double rz = 0.0;
        if (rem == 6)
        {
            if (!RoslynCsxHelpers.TryGetDouble(args[startIdx + 3].Expression, out rx)
                || !RoslynCsxHelpers.TryGetDouble(args[startIdx + 4].Expression, out ry)
                || !RoslynCsxHelpers.TryGetDouble(args[startIdx + 5].Expression, out rz))
            {
                return false;
            }
        }

        pose = new PoseDegreesModel(x, y, z, rx, ry, rz);
        return true;
    }

    private static bool TryParseChunksIndexer(ExpressionSyntax expr, out ChunkIndexModel chunk)
    {
        chunk = ChunkIndexModel.Zero;
        if (expr is not ElementAccessExpressionSyntax elemAccess
            || elemAccess.Expression is not IdentifierNameSyntax ident
            || ident.Identifier.ValueText != CsxApiSymbols.Chunks
            || elemAccess.ArgumentList.Arguments.Count != 2)
        {
            return false;
        }

        if (!RoslynCsxHelpers.TryGetInt(elemAccess.ArgumentList.Arguments[0].Expression, out int cx)
            || !RoslynCsxHelpers.TryGetInt(elemAccess.ArgumentList.Arguments[1].Expression, out int cz))
        {
            return false;
        }

        chunk = new ChunkIndexModel(cx, cz);
        return true;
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
            && TryParseGlobalInvocation(rootGlobal.Identifier.ValueText, calls[0], doc, builtSplineKeys, builtJunctionKeys))
        {
            return true;
        }

        if (calls.Count == 1 && TryParseChunksIndexer(rootReceiver, out ChunkIndexModel chunk))
        {
            InvocationExpressionSyntax call = calls[0];
            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;
            if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
                && (args.Count == 4 || args.Count == 7)
                && RoslynCsxHelpers.TryGetString(args[0].Expression, out string modelKey)
                && TryReadPose3Or6(args, 1, out PoseDegreesModel pose))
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
                return ApplySplineFactorySingleCall(calls[0], psf.Node, builtSplineKeys, builtJunctionKeys);
            }

            if (fNode is PendingJunctionFactory pjf && calls.Count == 1)
            {
                return ApplyJunctionFactorySingleCall(calls[0], pjf.Node);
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
                return ApplySplineCurveCalls(calls, tlSpline.Node);
            }

            if (tlName == CsxApiSymbols.Gradients)
            {
                return ApplySplineGradientCalls(calls, tlSpline.Node);
            }

            if (tlName == CsxApiSymbols.Cants)
            {
                return ApplySplineCantCalls(calls, tlSpline.Node);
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

    private static bool TryParseGlobalInvocation(
        string receiverName,
        InvocationExpressionSyntax call,
        WorldPlacementDocument doc,
        IReadOnlySet<string> builtSplineKeys,
        IReadOnlySet<string> builtJunctionKeys)
    {
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        switch (receiverName)
        {
            case CsxApiSymbols.Camera:
                if (method == CsxApiSymbols.Locate
                    && args.Count == 8
                    && RoslynCsxHelpers.TryGetInt(args[0].Expression, out int camCx)
                    && RoslynCsxHelpers.TryGetInt(args[1].Expression, out int camCz)
                    && CurveRuleCsxCodec.TryReadPose6(args, 2, out PoseDegreesModel camPose))
                {
                    doc.Camera.Pose = new WorldPoseDegreesModel(new ChunkIndexModel(camCx, camCz), camPose);
                    return true;
                }
                return false;

            case CsxApiSymbols.Avatar:
                if (method == CsxApiSymbols.Load && args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out string avatarPath))
                {
                    doc.Avatar ??= new AvatarSettingsModel();
                    doc.Avatar.XmlPath = avatarPath;
                    return true;
                }

                if (method == CsxApiSymbols.Locate
                    && (args.Count == 5 || args.Count == 8)
                    && RoslynCsxHelpers.TryGetInt(args[0].Expression, out int avCx)
                    && RoslynCsxHelpers.TryGetInt(args[1].Expression, out int avCz)
                    && TryReadPose3Or6(args, 2, out PoseDegreesModel avPose))
                {
                    doc.Avatar ??= new AvatarSettingsModel();
                    doc.Avatar.InitialPose = new WorldPoseDegreesModel(new ChunkIndexModel(avCx, avCz), avPose);
                    return true;
                }
                return false;

            case CsxApiSymbols.Environment:
                if (method == CsxApiSymbols.SetDefault && args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out string envPath))
                {
                    doc.EnvironmentPath = envPath;
                    return true;
                }
                return false;

            case CsxApiSymbols.DirectionalLight:
                if (method == CsxApiSymbols.SetColor && args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out string colorHex))
                {
                    doc.DirectionalLight.ColorHex = colorHex;
                    return true;
                }

                if (method == CsxApiSymbols.SetDirection
                    && args.Count == 3
                    && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double dx)
                    && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double dy)
                    && RoslynCsxHelpers.TryGetDouble(args[2].Expression, out double dz))
                {
                    doc.DirectionalLight.DirectionX = dx;
                    doc.DirectionalLight.DirectionY = dy;
                    doc.DirectionalLight.DirectionZ = dz;
                    return true;
                }

                if (method == CsxApiSymbols.SetIntensity && args.Count == 1 && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double intensity))
                {
                    doc.DirectionalLight.Intensity = intensity;
                    return true;
                }
                return false;

            case CsxApiSymbols.Background:
                if (method == CsxApiSymbols.Add && args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out string bgKey))
                {
                    doc.BackgroundModels.Add(bgKey);
                    return true;
                }
                return false;

            case CsxApiSymbols.Network:
                if (method == CsxApiSymbols.Connect
                    && args.Count == 2
                    && TryParsePortReference(args[0].Expression, builtSplineKeys, builtJunctionKeys, out PortReferenceModel? portA)
                    && TryParsePortReference(args[1].Expression, builtSplineKeys, builtJunctionKeys, out PortReferenceModel? portB))
                {
                    doc.Connections.Add(new ExplicitPortConnection(portA!, portB!));
                    return true;
                }
                return false;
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

    private static bool ApplySplineFactorySingleCall(
        InvocationExpressionSyntax call,
        SplinePlacementNode node,
        IReadOnlySet<string> builtSplineKeys,
        IReadOnlySet<string> builtJunctionKeys)
    {
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.ConnectBezier)
        {
            if (args.Count < 1 || 3 < args.Count)
            {
                return false;
            }

            if (!TryParsePortReference(args[0].Expression, builtSplineKeys, builtJunctionKeys, out PortReferenceModel? targetPort))
            {
                return false;
            }

            string? anchorId = null;
            double handleScale = 0.5;

            if (args.Count == 2)
            {
                if (RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchorId))
                {
                }
                else if (!RoslynCsxHelpers.TryGetDouble(args[1].Expression, out handleScale))
                {
                    return false;
                }
            }
            else if (args.Count == 3)
            {
                if (!RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchorId)
                    || !RoslynCsxHelpers.TryGetDouble(args[2].Expression, out handleScale))
                {
                    return false;
                }
            }

            node.ConnectBezier = new SplineConnectBezierModel(targetPort!, handleScale, anchorId);
            return true;
        }

        if (method == CsxApiSymbols.PutProp)
        {
            string? key = null;
            int bodyStartIdx = 0;
            if (2 <= args.Count
                && RoslynCsxHelpers.TryGetNullableString(args[0].Expression, out string? maybeKey)
                && RoslynCsxHelpers.TryGetStringList(args[1].Expression, out _))
            {
                key = maybeKey;
                bodyStartIdx = 1;
            }

            if (!CurveRuleCsxCodec.TryParsePropBody(
                args,
                bodyStartIdx,
                out List<string> models,
                out PoseDegreesModel pose,
                out AnchoredDistance from,
                out double span,
                out double interval,
                out int count))
            {
                return false;
            }

            SplineInstancePropRule rule = new SplineInstancePropRule
            {
                Key = key,
                Pose = pose,
                From = from,
                Span = span,
                Interval = interval,
                Count = count,
            };
            rule.ModelKeys.AddRange(models);
            node.Props.Add(rule);
            return true;
        }

        if (method == CsxApiSymbols.SkipProp && TryParseSkipRule(args, out SplineSkipRule? propSkip))
        {
            node.PropSkips.Add(propSkip!);
            return true;
        }

        if (method == CsxApiSymbols.PutExtrusion && CurveRuleCsxCodec.TryParseCurveExtrusion(args, out CurveExtrusionPlacementRule? extRule))
        {
            node.Extrusions.Add(extRule!);
            return true;
        }

        if (method == CsxApiSymbols.SkipExtrusion && TryParseSkipRule(args, out SplineSkipRule? extSkip))
        {
            node.ExtrusionSkips.Add(extSkip!);
            return true;
        }

        return false;
    }

    private static bool TryParseSkipRule(SeparatedSyntaxList<ArgumentSyntax> args, out SplineSkipRule? skip)
    {
        skip = null;
        if (args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out string keyOnly))
        {
            skip = new SplineSkipRule(keyOnly, null, null);
            return true;
        }

        if (args.Count == 3
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out string key)
            && RoslynCsxHelpers.TryParseAnchoredDistance(args[1], out AnchoredDistance from, out bool fromMax)
            && !fromMax
            && RoslynCsxHelpers.TryParseAnchoredDistance(args[2], out AnchoredDistance to, out _))
        {
            skip = new SplineSkipRule(key, from, to);
            return true;
        }

        return false;
    }

    private static bool ApplySplineCurveCalls(IReadOnlyList<InvocationExpressionSyntax> calls, SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineCurveKind(method, out SplineCurveSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineCurveSegmentKind.Straight && (args.Count == 1 || args.Count == 2)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double len))
            {
                string? anchor = null;
                if (args.Count == 2 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchor))
                {
                    return false;
                }

                node.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, len, anchor));
                continue;
            }

            if ((kind == SplineCurveSegmentKind.ByRadius || kind == SplineCurveSegmentKind.ByCurvature)
                && (args.Count == 2 || args.Count == 3)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double val)
                && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double arcLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[2], out anchor))
                {
                    return false;
                }

                node.Curves.Add(new SplineCurveSegment(kind, val, arcLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool ApplySplineGradientCalls(IReadOnlyList<InvocationExpressionSyntax> calls, SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineGradientKind(method, out SplineGradientSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineGradientSegmentKind.Constant && (args.Count == 1 || args.Count == 2)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double cLen))
            {
                string? anchor = null;
                if (args.Count == 2 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchor))
                {
                    return false;
                }

                node.Gradients.Add(new SplineGradientSegment(SplineGradientSegmentKind.Constant, 0.0, cLen, anchor));
                continue;
            }

            if (kind != SplineGradientSegmentKind.Constant && (args.Count == 2 || args.Count == 3)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double delta)
                && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double tLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[2], out anchor))
                {
                    return false;
                }

                node.Gradients.Add(new SplineGradientSegment(kind, delta, tLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool ApplySplineCantCalls(IReadOnlyList<InvocationExpressionSyntax> calls, SplinePlacementNode node)
    {
        foreach (InvocationExpressionSyntax call in calls)
        {
            string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
            if (method is null || !CsxApiSymbols.TryParseSplineCantKind(method, out SplineCantSegmentKind kind))
            {
                return false;
            }

            SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

            if (kind == SplineCantSegmentKind.Constant && (args.Count == 1 || args.Count == 2)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double cLen))
            {
                string? anchor = null;
                if (args.Count == 2 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(SplineCantSegmentKind.Constant, 0.0, 0.0, cLen, anchor));
                continue;
            }

            if (kind == SplineCantSegmentKind.TransitionToHeight && (args.Count == 3 || args.Count == 4)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double height)
                && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double gauge)
                && RoslynCsxHelpers.TryGetDouble(args[2].Expression, out double hLen))
            {
                string? anchor = null;
                if (args.Count == 4 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[3], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(SplineCantSegmentKind.TransitionToHeight, height, gauge, hLen, anchor));
                continue;
            }

            if (kind != SplineCantSegmentKind.Constant && kind != SplineCantSegmentKind.TransitionToHeight
                && (args.Count == 2 || args.Count == 3)
                && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double target)
                && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double tLen))
            {
                string? anchor = null;
                if (args.Count == 3 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[2], out anchor))
                {
                    return false;
                }

                node.Cants.Add(new SplineCantSegment(kind, target, 0.0, tLen, anchor));
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool ApplyJunctionFactorySingleCall(InvocationExpressionSyntax call, JunctionPlacementNode node)
    {
        if (RoslynCsxHelpers.GetInvokedMethodName(call) == CsxApiSymbols.PutProp
            && (call.ArgumentList.Arguments.Count == 4 || call.ArgumentList.Arguments.Count == 7)
            && RoslynCsxHelpers.TryGetString(call.ArgumentList.Arguments[0].Expression, out string modelKey)
            && TryReadPose3Or6(call.ArgumentList.Arguments, 1, out PoseDegreesModel pose))
        {
            node.Props.Add(new JunctionStaticPropPlacement(modelKey, pose));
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
