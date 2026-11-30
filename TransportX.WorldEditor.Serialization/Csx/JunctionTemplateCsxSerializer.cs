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
        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>(sliced.Diagnostics);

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
        Dictionary<string, JunctionPathTemplateModel> pathVars = new Dictionary<string, JunctionPathTemplateModel>(StringComparer.Ordinal);
        Dictionary<string, JunctionCurveTemplateModel> curveVars = new Dictionary<string, JunctionCurveTemplateModel>(StringComparer.Ordinal);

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
        key = string.Empty;
        origin = null;

        if (args.Count == 7 && RoslynCsxHelpers.TryGetString(args[0].Expression, out key)
            && CurveRuleCsxCodec.TryReadPose6(args, 1, out PoseDegreesModel absPose))
        {
            origin = JunctionCurveOriginModel.Absolute(absPose);
            return true;
        }

        if ((args.Count == 3 || args.Count == 9)
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out key)
            && RoslynCsxHelpers.TryGetString(args[1].Expression, out string portKey)
            && RoslynCsxHelpers.TryGetInt(args[2].Expression, out int pinIndex))
        {
            if (args.Count == 3)
            {
                origin = JunctionCurveOriginModel.FromPortPin(portKey, pinIndex);
                return true;
            }

            if (CurveRuleCsxCodec.TryReadPose6(args, 3, out PoseDegreesModel relOffset))
            {
                origin = JunctionCurveOriginModel.FromPortPinWithOffset(portKey, pinIndex, relOffset);
                return true;
            }
        }

        return false;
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
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (method == CsxApiSymbols.AddPort && args.Count == 8
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out string portKey)
            && RoslynCsxHelpers.TryGetString(args[1].Expression, out string portLayout)
            && CurveRuleCsxCodec.TryReadPose6(args, 2, out PoseDegreesModel portPose))
        {
            doc.Ports.Add(new JunctionPortDefinition(portKey, portLayout, portPose));
            return true;
        }

        if (method == CsxApiSymbols.AddRelay && args.Count == 9
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out string inKey)
            && RoslynCsxHelpers.TryGetString(args[1].Expression, out string outKey)
            && RoslynCsxHelpers.TryGetString(args[2].Expression, out string relayLayout)
            && CurveRuleCsxCodec.TryReadPose6(args, 3, out PoseDegreesModel relayPose))
        {
            doc.Relays.Add(new JunctionRelayDefinition(inKey, outKey, relayLayout, relayPose));
            return true;
        }

        if (method == CsxApiSymbols.PutProp && (args.Count == 4 || args.Count == 7)
            && RoslynCsxHelpers.TryGetString(args[0].Expression, out string modelKey)
            && RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double x)
            && RoslynCsxHelpers.TryGetDouble(args[2].Expression, out double y)
            && RoslynCsxHelpers.TryGetDouble(args[3].Expression, out double z))
        {
            double rx = 0.0;
            double ry = 0.0;
            double rz = 0.0;
            if (args.Count == 7
                && (!RoslynCsxHelpers.TryGetDouble(args[4].Expression, out rx)
                    || !RoslynCsxHelpers.TryGetDouble(args[5].Expression, out ry)
                    || !RoslynCsxHelpers.TryGetDouble(args[6].Expression, out rz)))
            {
                return false;
            }

            doc.Props.Add(new JunctionStaticPropPlacement(modelKey, new PoseDegreesModel(x, y, z, rx, ry, rz)));
            return true;
        }

        return false;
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
        string? method = RoslynCsxHelpers.GetInvokedMethodName(call);
        if (method is null || !CsxApiSymbols.TryParseJunctionWidthKind(method, out JunctionWidthSegmentKind kind))
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> args = call.ArgumentList.Arguments;

        if (kind == JunctionWidthSegmentKind.Constant && (args.Count == 1 || args.Count == 2))
        {
            if (!RoslynCsxHelpers.TryParseAnchoredDistance(args[0], out AnchoredDistance length, out bool isMax) || isMax)
            {
                return false;
            }

            string? anchor = null;
            if (args.Count == 2 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[1], out anchor))
            {
                return false;
            }

            path.WidthSegments.Add(new JunctionWidthSegment(JunctionWidthSegmentKind.Constant, 0.0, 0.0, length, anchor));
            return true;
        }

        if (kind == JunctionWidthSegmentKind.TransitionTo && (args.Count == 3 || args.Count == 4))
        {
            if (!RoslynCsxHelpers.TryGetDouble(args[0].Expression, out double left)
                || !RoslynCsxHelpers.TryGetDouble(args[1].Expression, out double right)
                || !RoslynCsxHelpers.TryParseAnchoredDistance(args[2], out AnchoredDistance length, out bool isMax)
                || isMax)
            {
                return false;
            }

            string? anchor = null;
            if (args.Count == 4 && !RoslynCsxHelpers.IsCanonicalOutAnchorArgument(args[3], out anchor))
            {
                return false;
            }

            path.WidthSegments.Add(new JunctionWidthSegment(JunctionWidthSegmentKind.TransitionTo, left, right, length, anchor));
            return true;
        }

        return false;
    }
}
