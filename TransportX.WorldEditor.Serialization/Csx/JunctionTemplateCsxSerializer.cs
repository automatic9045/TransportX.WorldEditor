using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Serialization.Diagnostics;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Csx;

/// <summary>
/// Parses and generates single-file junction template scripts (<c>Templates/Junctions/&lt;Key&gt;.csx</c>).
/// </summary>
public static class JunctionTemplateCsxSerializer
{
    public static (JunctionTemplateDocument? Document, IReadOnlyList<ParseDiagnostic> Diagnostics) Parse(
        string filePath,
        string sourceText,
        string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(sourceText);

        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(filePath, sourceText);
        List<ParseDiagnostic> diagnostics = new(sliced.Diagnostics);
        foreach (CsxPreBuildBlock orphan in sliced.PreBuildBlocks)
        {
            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                orphan.MarkerStartLine,
                1,
                "ジャンクションテンプレート内では '// <user-prebuild>' を使用できません。"));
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

        JunctionTemplateDocument doc = new JunctionTemplateDocument
        {
            RelativePath = relativePath,
            UserCode = sliced.UserCode,
        };

        string? junctionVarName = null;
        Dictionary<string, JunctionPathTemplateModel> pathVars = new(StringComparer.Ordinal);
        Dictionary<string, JunctionCurveTemplateModel> curveVars = new(StringComparer.Ordinal);
        foreach (StatementSyntax statement in statements)
        {
            if (statement is EmptyStatementSyntax)
            {
                continue;
            }

            if (junctionVarName is null
                && statement is LocalDeclarationStatementSyntax createDecl
                && createDecl.Declaration.Variables.Count == 1
                && createDecl.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax createInv
                && TryParseCreateJunction(createInv, out string templateKey))
            {
                junctionVarName = createDecl.Declaration.Variables[0].Identifier.ValueText;
                doc.Key = templateKey;
                continue;
            }

            if (junctionVarName is not null
                && statement is LocalDeclarationStatementSyntax localDecl
                && localDecl.Declaration.Variables.Count == 1
                && localDecl.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax initInv)
            {
                string varName = localDecl.Declaration.Variables[0].Identifier.ValueText;
                if (TryParseWireOrAddCurve(junctionVarName, varName, initInv, doc, pathVars, curveVars))
                {
                    continue;
                }
            }

            if (junctionVarName is not null
                && statement is ExpressionStatementSyntax exprStmt
                && exprStmt.Expression is InvocationExpressionSyntax stmtInv)
            {
                if (TryParseStatementInvocation(junctionVarName, stmtInv, doc, pathVars, curveVars))
                {
                    continue;
                }
            }

            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                RoslynCsxHelpers.GetActualLine(sliced, statement),
                RoslynCsxHelpers.GetColumn(statement),
                $"JunctionTemplate の <editor-generated> 内で不正または未知のステートメントです: {statement}"));
        }

        if (junctionVarName is null && !RoslynCsxHelpers.HasError(diagnostics))
        {
            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                filePath,
                sliced.EditorGeneratedStartLine,
                1,
                "Network.Templates.CreateJunction(...) 宣言が見つかりません。"));
        }

        return RoslynCsxHelpers.HasError(diagnostics) ? (null, diagnostics) : (doc, diagnostics);
    }

    public static string Generate(JunctionTemplateDocument document, string editorCsxLoadPath = "../../__Editor.csx")
    {
        ArgumentNullException.ThrowIfNull(editorCsxLoadPath);
        return Generate(document, string.IsNullOrWhiteSpace(editorCsxLoadPath) ? Array.Empty<string>() : [editorCsxLoadPath]);
    }

    public static string Generate(JunctionTemplateDocument document, IEnumerable<string> loadDirectives)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(loadDirectives);

        CsxCodeWriter writer = new();
        HashSet<string> usedVarNames = new(StringComparer.Ordinal) { CsxApiSymbols.JunctionTemplateVar };
        HashSet<string> declaredAnchors = new(StringComparer.Ordinal);

        writer.AppendDeclaration(
            CsxApiSymbols.JunctionTemplateVar,
            CsxCodeWriter.FormatCallExpr(
                CsxApiSymbols.NetworkTemplatesPath,
                CsxApiSymbols.CreateJunction,
                CsxCodeWriter.FormatString(document.Key)));

        foreach (JunctionPortDefinition port in document.Ports)
        {
            writer.AppendCall(
                CsxApiSymbols.JunctionTemplateVar,
                CsxApiSymbols.AddPort,
                CsxCodeWriter.FormatString(port.Key),
                CsxCodeWriter.FormatString(port.LayoutKey),
                CsxCodeWriter.FormatPoseArgs(port.Pose));
        }

        foreach (JunctionRelayDefinition relay in document.Relays)
        {
            writer.AppendCall(
                CsxApiSymbols.JunctionTemplateVar,
                CsxApiSymbols.AddRelay,
                CsxCodeWriter.FormatString(relay.InputKey),
                CsxCodeWriter.FormatString(relay.OutputKey),
                CsxCodeWriter.FormatString(relay.LayoutKey),
                CsxCodeWriter.FormatPoseArgs(relay.Pose));
        }

        foreach (JunctionPathTemplateModel path in document.Paths)
        {
            writer.AppendBlankLine();
            string pathVar = AllocateUniqueVarName(CsxApiSymbols.PathVarPrefix, path.Key, usedVarNames);

            writer.AppendDeclaration(
                pathVar,
                CsxCodeWriter.FormatCallExpr(
                    CsxApiSymbols.JunctionTemplateVar,
                    CsxApiSymbols.Wire,
                    CsxCodeWriter.FormatString(path.Key),
                    CsxCodeWriter.FormatString(path.FromPortKey),
                    CsxCodeWriter.FormatInt(path.FromPinIndex),
                    CsxCodeWriter.FormatString(path.ToPortKey),
                    CsxCodeWriter.FormatInt(path.ToPinIndex)));

            if (!string.IsNullOrWhiteSpace(path.AllowedTrafficGroupKey))
            {
                writer.AppendCall(
                    pathVar,
                    CsxApiSymbols.AllowTraffic,
                    CsxCodeWriter.FormatString(path.AllowedTrafficGroupKey));
            }

            if (path.TrafficDensityFactor.HasValue)
            {
                writer.AppendCall(
                    pathVar,
                    CsxApiSymbols.TrafficDensity,
                    CsxCodeWriter.FormatNumber(path.TrafficDensityFactor.Value));
            }

            AppendSegments(writer, pathVar, path.Segments, declaredAnchors);

            if (0 < path.WidthSegments.Count)
            {
                writer.BeginFluentChain($"{pathVar}.{CsxApiSymbols.Width}");
                for (int i = 0; i < path.WidthSegments.Count; i++)
                {
                    JunctionWidthSegment ws = path.WidthSegments[i];
                    string method = CsxApiSymbols.GetMethodName(ws.Kind);
                    string lenExpr = DistanceExprCodec.Format(ws.Length);
                    bool hasAnchor = !string.IsNullOrEmpty(ws.OutputAnchorId);

                    if (ws.Kind == JunctionWidthSegmentKind.Constant)
                    {
                        if (hasAnchor)
                        {
                            writer.AppendFluentStep(method, lenExpr, CsxCodeWriter.FormatOutAnchor(ws.OutputAnchorId!, declaredAnchors));
                        }
                        else
                        {
                            writer.AppendFluentStep(method, lenExpr);
                        }
                    }
                    else
                    {
                        string leftStr = CsxCodeWriter.FormatNumber(ws.LeftWidth);
                        string rightStr = CsxCodeWriter.FormatNumber(ws.RightWidth);
                        if (hasAnchor)
                        {
                            writer.AppendFluentStep(method, leftStr, rightStr, lenExpr, CsxCodeWriter.FormatOutAnchor(ws.OutputAnchorId!, declaredAnchors));
                        }
                        else
                        {
                            writer.AppendFluentStep(method, leftStr, rightStr, lenExpr);
                        }
                    }
                }

                writer.EndStatement();
            }

            foreach (CurveExtrusionPlacementRule ext in path.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, pathVar, ext));
            }

            foreach (CurvePropPlacementRule prop in path.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, pathVar, prop));
            }
        }

        foreach (JunctionCurveTemplateModel curve in document.Curves)
        {
            writer.AppendBlankLine();
            string curveVar = AllocateUniqueVarName(CsxApiSymbols.CurveVarPrefix, curve.Key, usedVarNames);

            string addCurveExpr;
            if (curve.Origin.Kind == JunctionCurveOriginKind.AbsolutePose)
            {
                addCurveExpr = CsxCodeWriter.FormatCallExpr(
                    CsxApiSymbols.JunctionTemplateVar,
                    CsxApiSymbols.AddCurve,
                    CsxCodeWriter.FormatString(curve.Key),
                    CsxCodeWriter.FormatPoseArgs(curve.Origin.Pose));
            }
            else if (curve.Origin.HasPortPinOffset)
            {
                addCurveExpr = CsxCodeWriter.FormatCallExpr(
                    CsxApiSymbols.JunctionTemplateVar,
                    CsxApiSymbols.AddCurve,
                    CsxCodeWriter.FormatString(curve.Key),
                    CsxCodeWriter.FormatString(curve.Origin.PortKey ?? string.Empty),
                    CsxCodeWriter.FormatInt(curve.Origin.PinIndex),
                    CsxCodeWriter.FormatPoseArgs(curve.Origin.Pose));
            }
            else
            {
                addCurveExpr = CsxCodeWriter.FormatCallExpr(
                    CsxApiSymbols.JunctionTemplateVar,
                    CsxApiSymbols.AddCurve,
                    CsxCodeWriter.FormatString(curve.Key),
                    CsxCodeWriter.FormatString(curve.Origin.PortKey ?? string.Empty),
                    CsxCodeWriter.FormatInt(curve.Origin.PinIndex));
            }

            writer.AppendDeclaration(curveVar, addCurveExpr);
            AppendSegments(writer, curveVar, curve.Segments, declaredAnchors);

            foreach (CurveExtrusionPlacementRule ext in curve.Extrusions)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveExtrusion(CsxCodeWriter.DefaultIndent, curveVar, ext));
            }

            foreach (CurvePropPlacementRule prop in curve.Props)
            {
                writer.AppendRaw(CurveRuleCsxCodec.FormatCurveProp(CsxCodeWriter.DefaultIndent, curveVar, prop));
            }
        }

        if (0 < document.Props.Count)
        {
            writer.AppendBlankLine();
            foreach (JunctionStaticPropPlacement prop in document.Props)
            {
                writer.AppendCall(
                    CsxApiSymbols.JunctionTemplateVar,
                    CsxApiSymbols.PutProp,
                    CsxCodeWriter.FormatString(prop.ModelKey),
                    CsxCodeWriter.FormatPoseArgs(prop.Pose));
            }
        }

        return RoslynCsxHelpers.WrapCanonicalCsxFile(loadDirectives, writer.ToCode(), document.UserCode);
    }

    internal static string AllocateUniqueVarName(string prefix, string key, HashSet<string> usedNames)
    {
        string baseName = string.IsNullOrEmpty(key)
            ? $"{prefix}_Anon"
            : $"{prefix}_{RoslynCsxHelpers.SanitizeIdentifier(key)}";
        return UniqueKeyUtilities.AllocateUniqueName(baseName, usedNames);
    }

    private static void AppendSegments(
        CsxCodeWriter writer,
        string targetVar,
        IReadOnlyList<JunctionCurveSegment> segments,
        HashSet<string> declaredAnchors)
    {
        if (segments.Count == 0)
        {
            return;
        }

        writer.BeginFluentChain(targetVar);
        foreach (JunctionCurveSegment seg in segments)
        {
            string method = CsxApiSymbols.GetMethodName(seg.Kind);
            bool hasAnchor = !string.IsNullOrEmpty(seg.OutputAnchorId);
            bool hasScale = seg.HandleScale != 0.5;

            switch (seg.Kind)
            {
                case JunctionCurveSegmentKind.StraightTo:
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(
                            method,
                            CsxCodeWriter.FormatPoseArgs(seg.TargetPose),
                            CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, CsxCodeWriter.FormatPoseArgs(seg.TargetPose));
                    }
                    break;

                case JunctionCurveSegmentKind.BezierTo:
                    if (hasAnchor && hasScale)
                    {
                        writer.AppendFluentStep(
                            method,
                            CsxCodeWriter.FormatPoseArgs(seg.TargetPose),
                            CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors),
                            CsxCodeWriter.FormatNumber(seg.HandleScale));
                    }
                    else if (hasAnchor)
                    {
                        writer.AppendFluentStep(
                            method,
                            CsxCodeWriter.FormatPoseArgs(seg.TargetPose),
                            CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else if (hasScale)
                    {
                        writer.AppendFluentStep(
                            method,
                            CsxCodeWriter.FormatPoseArgs(seg.TargetPose),
                            CsxCodeWriter.FormatNumber(seg.HandleScale));
                    }
                    else
                    {
                        writer.AppendFluentStep(method, CsxCodeWriter.FormatPoseArgs(seg.TargetPose));
                    }
                    break;

                case JunctionCurveSegmentKind.StraightToEnd:
                    if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else
                    {
                        writer.AppendFluentStep(method);
                    }
                    break;

                case JunctionCurveSegmentKind.BezierToEnd:
                    if (hasAnchor && hasScale)
                    {
                        writer.AppendFluentStep(
                            method,
                            CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors),
                            CsxCodeWriter.FormatNumber(seg.HandleScale));
                    }
                    else if (hasAnchor)
                    {
                        writer.AppendFluentStep(method, CsxCodeWriter.FormatOutAnchor(seg.OutputAnchorId!, declaredAnchors));
                    }
                    else if (hasScale)
                    {
                        writer.AppendFluentStep(method, CsxCodeWriter.FormatNumber(seg.HandleScale));
                    }
                    else
                    {
                        writer.AppendFluentStep(method);
                    }
                    break;
            }
        }

        writer.EndStatement();
    }

    private static bool TryParseCreateJunction(InvocationExpressionSyntax inv, out string key)
    {
        key = string.Empty;
        if (inv.Expression is not MemberAccessExpressionSyntax ma
            || ma.Name.Identifier.ValueText != CsxApiSymbols.CreateJunction
            || ma.Expression.ToString() != CsxApiSymbols.NetworkTemplatesPath)
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = inv.ArgumentList.Arguments;
        return args.Count == 1 && RoslynCsxHelpers.TryGetString(args[0].Expression, out key);
    }

    private static bool TryParseWireOrAddCurve(
        string junctionVarName,
        string localVarName,
        InvocationExpressionSyntax initInv,
        JunctionTemplateDocument doc,
        Dictionary<string, JunctionPathTemplateModel> pathVars,
        Dictionary<string, JunctionCurveTemplateModel> curveVars)
    {
        if (pathVars.ContainsKey(localVarName) || curveVars.ContainsKey(localVarName))
        {
            return false;
        }

        (ExpressionSyntax root, List<InvocationExpressionSyntax> calls) = RoslynCsxHelpers.UnwrapFluentChain(initInv);
        if (root is not IdentifierNameSyntax rootIdent || rootIdent.Identifier.ValueText != junctionVarName || calls.Count == 0)
        {
            return false;
        }

        InvocationExpressionSyntax firstCall = calls[0];
        string? firstMethod = RoslynCsxHelpers.GetInvokedMethodName(firstCall);

        if (firstMethod == CsxApiSymbols.Wire)
        {
            SeparatedSyntaxList<ArgumentSyntax> args = firstCall.ArgumentList.Arguments;
            if (args.Count != 5
                || !RoslynCsxHelpers.TryGetString(args[0].Expression, out string key)
                || !RoslynCsxHelpers.TryGetString(args[1].Expression, out string fromPort)
                || !RoslynCsxHelpers.TryGetInt(args[2].Expression, out int fromPin)
                || !RoslynCsxHelpers.TryGetString(args[3].Expression, out string toPort)
                || !RoslynCsxHelpers.TryGetInt(args[4].Expression, out int toPin))
            {
                return false;
            }

            JunctionPathTemplateModel path = new JunctionPathTemplateModel
            {
                Key = key,
                FromPortKey = fromPort,
                FromPinIndex = fromPin,
                ToPortKey = toPort,
                ToPinIndex = toPin,
            };

            for (int i = 1; i < calls.Count; i++)
            {
                if (!ApplyPathMethodCall(calls[i], path))
                {
                    return false;
                }
            }

            doc.Paths.Add(path);
            pathVars[localVarName] = path;
            return true;
        }

        if (firstMethod == CsxApiSymbols.AddCurve)
        {
            if (!TryParseAddCurveOrigin(firstCall.ArgumentList.Arguments, out string curveKey, out JunctionCurveOriginModel? origin))
            {
                return false;
            }

            JunctionCurveTemplateModel curve = new JunctionCurveTemplateModel
            {
                Key = curveKey,
                Origin = origin!,
            };

            for (int i = 1; i < calls.Count; i++)
            {
                if (!ApplyCurveMethodCall(calls[i], curve))
                {
                    return false;
                }
            }

            doc.Curves.Add(curve);
            curveVars[localVarName] = curve;
            return true;
        }

        return false;
    }

    private static bool TryParseAddCurveOrigin(
        SeparatedSyntaxList<ArgumentSyntax> args,
        out string key,
        out JunctionCurveOriginModel? origin)
    {
        return CurveRuleCsxCodec.TryParseJunctionAddCurveOrigin(args, LiteralCsxValueResolver.Instance, out key, out origin);
    }

    private static bool TryParseStatementInvocation(
        string junctionVarName,
        InvocationExpressionSyntax invocation,
        JunctionTemplateDocument doc,
        IReadOnlyDictionary<string, JunctionPathTemplateModel> pathVars,
        IReadOnlyDictionary<string, JunctionCurveTemplateModel> curveVars)
    {
        (ExpressionSyntax root, List<InvocationExpressionSyntax> calls) = RoslynCsxHelpers.UnwrapFluentChain(invocation);
        if (calls.Count == 0)
        {
            return false;
        }

        if (root is IdentifierNameSyntax targetIdent)
        {
            string targetName = targetIdent.Identifier.ValueText;

            if (targetName == junctionVarName && calls.Count == 1)
            {
                return TryApplyJunctionCall(calls[0], doc);
            }

            if (pathVars.TryGetValue(targetName, out JunctionPathTemplateModel? path))
            {
                foreach (InvocationExpressionSyntax call in calls)
                {
                    if (!ApplyPathMethodCall(call, path))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (curveVars.TryGetValue(targetName, out JunctionCurveTemplateModel? curve))
            {
                foreach (InvocationExpressionSyntax call in calls)
                {
                    if (!ApplyCurveMethodCall(call, curve))
                    {
                        return false;
                    }
                }

                return true;
            }
        }
        else if (root is MemberAccessExpressionSyntax propAccess
            && propAccess.Name.Identifier.ValueText == CsxApiSymbols.Width
            && propAccess.Expression is IdentifierNameSyntax pathIdent
            && pathVars.TryGetValue(pathIdent.Identifier.ValueText, out JunctionPathTemplateModel? widthPath))
        {
            foreach (InvocationExpressionSyntax call in calls)
            {
                if (!ApplyWidthCall(call, widthPath))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool TryApplyJunctionCall(InvocationExpressionSyntax call, JunctionTemplateDocument doc)
    {
        return CurveRuleCsxCodec.TryParseJunctionTemplateCall(call, LiteralCsxValueResolver.Instance, doc);
    }

    private static bool ApplyPathMethodCall(InvocationExpressionSyntax call, JunctionPathTemplateModel path)
    {
        if (CurveRuleCsxCodec.TryParseJunctionCurveSegment(call, allowToEnd: true, out JunctionCurveSegment? seg))
        {
            path.Segments.Add(seg!);
            return true;
        }

        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.AllowTraffic && args.Count == 1
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out string groupKey))
        {
            path.AllowedTrafficGroupKey = groupKey;
            return true;
        }

        if (method == CsxApiSymbols.TrafficDensity && args.Count == 1
            && RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double factor))
        {
            path.TrafficDensityFactor = factor;
            return true;
        }

        if (method == CsxApiSymbols.PutProp && CurveRuleCsxCodec.TryParseCurveProp(args, out CurvePropPlacementRule? propRule))
        {
            path.Props.Add(propRule!);
            return true;
        }

        if (method == CsxApiSymbols.PutExtrusion && CurveRuleCsxCodec.TryParseCurveExtrusion(args, out CurveExtrusionPlacementRule? extRule))
        {
            path.Extrusions.Add(extRule!);
            return true;
        }

        return false;
    }

    private static bool ApplyCurveMethodCall(InvocationExpressionSyntax call, JunctionCurveTemplateModel curve)
    {
        if (CurveRuleCsxCodec.TryParseJunctionCurveSegment(call, allowToEnd: false, out JunctionCurveSegment? seg))
        {
            curve.Segments.Add(seg!);
            return true;
        }

        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.PutProp && CurveRuleCsxCodec.TryParseCurveProp(args, out CurvePropPlacementRule? propRule))
        {
            curve.Props.Add(propRule!);
            return true;
        }

        if (method == CsxApiSymbols.PutExtrusion && CurveRuleCsxCodec.TryParseCurveExtrusion(args, out CurveExtrusionPlacementRule? extRule))
        {
            curve.Extrusions.Add(extRule!);
            return true;
        }

        return false;
    }

    private static bool ApplyWidthCall(InvocationExpressionSyntax call, JunctionPathTemplateModel path)
    {
        if (CurveRuleCsxCodec.TryParseJunctionWidthSegment(call, LiteralCsxValueResolver.Instance, anchorAliases: null, out JunctionWidthSegment? seg))
        {
            path.WidthSegments.Add(seg!);
            return true;
        }

        return false;
    }
}
