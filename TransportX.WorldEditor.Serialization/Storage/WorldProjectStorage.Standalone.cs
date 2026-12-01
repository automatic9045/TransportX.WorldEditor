using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Serialization.Import;
using TransportX.WorldEditor.Serialization.Lists;
using TransportX.WorldEditor.Serialization.Sidecar;
using TransportX.WorldEditor.Serialization.Xml;
using DiagnosticSeverity = TransportX.WorldEditor.Serialization.Diagnostics.DiagnosticSeverity;

namespace TransportX.WorldEditor.Serialization.Storage;

public static partial class WorldProjectStorage
{
    /// <summary>
    /// Saves only standalone template files (<see cref="WorldFileKind.SplineTemplateCsx"/> and
    /// <see cref="WorldFileKind.JunctionTemplateCsx"/>) without touching world manifest, init, or sidecar files.
    /// </summary>
    public static WorldProjectSaveResult SaveStandaloneTemplates(WorldProject project, bool dirtyOnly = true)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<WorldFileTarget> targets = new();
        if (dirtyOnly)
        {
            foreach (WorldFileTarget dirty in project.DirtyFiles)
            {
                if (dirty.Kind is WorldFileKind.SplineTemplateCsx or WorldFileKind.JunctionTemplateCsx)
                {
                    targets.Add(dirty);
                }
            }
        }
        else
        {
            foreach (SplineTemplateDocument st in project.SplineTemplates.Values)
            {
                targets.Add(new WorldFileTarget(WorldFileKind.SplineTemplateCsx, GetSplineTemplateRelativePath(st)));
            }

            foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values)
            {
                targets.Add(new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, GetJunctionTemplateRelativePath(jt)));
            }
        }

        return SaveStandaloneTargets(project, targets);
    }

    /// <summary>
    /// Saves a single standalone template target without touching other open standalone templates.
    /// </summary>
    public static WorldProjectSaveResult SaveStandaloneTemplate(WorldProject project, WorldFileTarget target)
    {
        ArgumentNullException.ThrowIfNull(project);
        return SaveStandaloneTargets(project, [target]);
    }

    private static WorldProjectSaveResult SaveStandaloneTargets(WorldProject project, IReadOnlyList<WorldFileTarget> targets)
    {
        List<string> written = new();
        List<string> skipped = new();

        foreach (WorldFileTarget target in targets)
        {
            string normalizedRel = WorldProject.NormalizeRelativePath(target.RelativePath);
            if (project.IsProtected(normalizedRel) || project.StandalonePendingSaveAs.Contains(normalizedRel))
            {
                skipped.Add(normalizedRel);
                continue;
            }

            string fullPath = project.StandaloneFullPaths.TryGetValue(normalizedRel, out string? mappedFull)
                ? mappedFull
                : Path.Combine(project.WorldDirectory, normalizedRel);

            IReadOnlyList<string> loadDirectives = project.StandaloneLoadDirectives.TryGetValue(normalizedRel, out IReadOnlyList<string>? preserved)
                ? preserved
                : Array.Empty<string>();

            if (target.Kind == WorldFileKind.SplineTemplateCsx)
            {
                SplineTemplateDocument? splineTpl = project.SplineTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (splineTpl is not null)
                {
                    WriteUtf8File(fullPath, SplineTemplateCsxSerializer.Generate(splineTpl, loadDirectives));
                    written.Add(fullPath);
                    project.DirtyFiles.Remove(target);
                }
            }
            else if (target.Kind == WorldFileKind.JunctionTemplateCsx)
            {
                JunctionTemplateDocument? junctionTpl = project.JunctionTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (junctionTpl is not null)
                {
                    WriteUtf8File(fullPath, JunctionTemplateCsxSerializer.Generate(junctionTpl, loadDirectives));
                    written.Add(fullPath);
                    project.DirtyFiles.Remove(target);
                }
            }
        }

        return new WorldProjectSaveResult(written, skipped, Array.Empty<ParseDiagnostic>());
    }

    /// <summary>
    /// Searches parent directories from <paramref name="templateFullPath"/> for a world entry script
    /// (<c>World.csx</c>, world info XML entry script, or <c>Init.csx</c>), recursively follows <c>#load</c>
    /// directives, and loads lane layouts, cross-sections, traffic definitions, and model lists as read-only
    /// preview/dropdown context.
    /// </summary>
    public static bool TryLoadNearbyReadOnlyContext(WorldProject standaloneProject, string templateFullPath, out string? discoveredWorldDir)
    {
        ArgumentNullException.ThrowIfNull(standaloneProject);
        ArgumentNullException.ThrowIfNull(templateFullPath);

        discoveredWorldDir = null;
        string normalizedTemplateFull = Path.GetFullPath(templateFullPath);
        string? dir = Path.GetDirectoryName(normalizedTemplateFull);

        string? highestWorldEntryScript = null;
        string? highestWorldDir = null;
        List<string> discoveredInitScripts = new();
        string? highestInitDir = null;

        for (int depth = 0; depth <= 6 && !string.IsNullOrEmpty(dir); depth++)
        {
            string candidateWorld = Path.Combine(dir, "World.csx");
            if (File.Exists(candidateWorld))
            {
                highestWorldEntryScript = Path.GetFullPath(candidateWorld);
                highestWorldDir = Path.GetFullPath(dir);
            }
            else if (TryResolveEntryScriptFromSiblingWorldInfo(dir, out string? xmlEntryScript) && xmlEntryScript is not null)
            {
                highestWorldEntryScript = xmlEntryScript;
                highestWorldDir = Path.GetFullPath(dir);
            }

            string candidateInit = Path.Combine(dir, "Init.csx");
            if (File.Exists(candidateInit))
            {
                discoveredInitScripts.Add(Path.GetFullPath(candidateInit));
                highestInitDir = Path.GetFullPath(dir);
            }

            DirectoryInfo? parent = Directory.GetParent(dir);
            dir = parent?.FullName;
        }

        string? rootDir = highestWorldDir ?? highestInitDir;
        List<string> seedScripts = new();
        if (highestWorldEntryScript is not null)
        {
            seedScripts.Add(highestWorldEntryScript);
        }

        for (int i = discoveredInitScripts.Count - 1; 0 <= i; i--)
        {
            seedScripts.Add(discoveredInitScripts[i]);
        }

        seedScripts.Add(normalizedTemplateFull);

        if (rootDir is null)
        {
            // No parent World.csx / Init.csx found; only proceed if the template itself has #load directives
            if (!File.Exists(normalizedTemplateFull))
            {
                return false;
            }

            IReadOnlyList<string> selfLoads = CsxTemplateClassifier.ExtractLoadDirectives(
                normalizedTemplateFull,
                File.ReadAllText(normalizedTemplateFull, Encoding.UTF8));
            if (selfLoads.Count == 0)
            {
                return false;
            }

            rootDir = Path.GetDirectoryName(normalizedTemplateFull) ?? ".";
        }

        discoveredWorldDir = rootDir;
        standaloneProject.WorldDirectory = rootDir;

        InitDocument collectedInit = new() { RelativePath = "Init.csx" };
        List<CrossSectionListEntry> legacyCrossSections = new();
        HashSet<string> visitedScripts = new(StringComparer.OrdinalIgnoreCase);
        ImportExpressionEvaluator evaluator = new();

        foreach (string seed in seedScripts)
        {
            CollectInitResourcesFromScriptGraph(
                seed,
                rootDir,
                collectedInit,
                legacyCrossSections,
                visitedScripts,
                evaluator);
        }

        standaloneProject.Init = collectedInit;
        List<ParseDiagnostic> ignoredDiagnostics = new();
        LoadInitResources(standaloneProject, rootDir, ignoredDiagnostics);

        foreach (CrossSectionListEntry legacyEntry in legacyCrossSections)
        {
            if (string.IsNullOrWhiteSpace(legacyEntry.Key) || string.IsNullOrWhiteSpace(legacyEntry.RelativePath))
            {
                continue;
            }

            string csFullPath = Path.GetFullPath(Path.Combine(rootDir, legacyEntry.RelativePath));
            if (!File.Exists(csFullPath))
            {
                continue;
            }

            string csWorldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(rootDir, csFullPath));
            string csXml = File.ReadAllText(csFullPath, Encoding.UTF8);
            (CrossSectionDocument? csDoc, _) = CrossSectionXmlSerializer.Parse(legacyEntry.Key, csWorldRel, csFullPath, csXml);
            if (csDoc is not null)
            {
                standaloneProject.CrossSections[csDoc.Key] = csDoc;
            }
        }

        return highestWorldDir is not null
            || highestInitDir is not null
            || 0 < standaloneProject.LaneLayouts.Count
            || 0 < standaloneProject.CrossSections.Count
            || 0 < standaloneProject.ModelLists.Count;
    }

    private static bool TryResolveEntryScriptFromSiblingWorldInfo(string worldDir, out string? entryScriptFullPath)
    {
        entryScriptFullPath = null;
        string trimmedDir = worldDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string dirName = Path.GetFileName(trimmedDir);
        DirectoryInfo? parent = Directory.GetParent(trimmedDir);
        if (string.IsNullOrEmpty(dirName) || parent is null)
        {
            return false;
        }

        string candidateXml = Path.Combine(parent.FullName, $"{dirName}.xml");
        if (!File.Exists(candidateXml))
        {
            return false;
        }

        try
        {
            string xmlText = File.ReadAllText(candidateXml, Encoding.UTF8);
            (WorldInfoModel? worldInfo, _) = WorldInfoXmlSerializer.Parse(candidateXml, xmlText);
            if (worldInfo is null || worldInfo.Args.Count == 0)
            {
                return false;
            }

            string rawArg = worldInfo.Args[0];
            string? resolved = null;
            string byDataRoot = Path.GetFullPath(Path.Combine(parent.FullName, rawArg));
            if (File.Exists(byDataRoot))
            {
                resolved = byDataRoot;
            }
            else
            {
                DirectoryInfo? grandParent = parent.Parent;
                if (grandParent is not null)
                {
                    string byAuthorParent = Path.GetFullPath(Path.Combine(grandParent.FullName, rawArg));
                    if (File.Exists(byAuthorParent))
                    {
                        resolved = byAuthorParent;
                    }
                }
            }

            if (resolved is not null && string.Equals(Path.GetExtension(resolved), ".csx", StringComparison.OrdinalIgnoreCase))
            {
                entryScriptFullPath = resolved;
                return true;
            }
        }
        catch
        {
            // Ignore malformed unrelated XML files when probing nearby context.
        }

        return false;
    }

    private static void CollectInitResourcesFromScriptGraph(
        string scriptFullPath,
        string rootWorldDir,
        InitDocument targetInit,
        List<CrossSectionListEntry> legacyCrossSections,
        HashSet<string> visitedScripts,
        ImportExpressionEvaluator evaluator)
    {
        string normalizedFull = Path.GetFullPath(scriptFullPath);
        if (!visitedScripts.Add(normalizedFull) || !File.Exists(normalizedFull))
        {
            return;
        }

        if (string.Equals(Path.GetFileName(normalizedFull), "__Editor.csx", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string sourceText;
        try
        {
            sourceText = File.ReadAllText(normalizedFull, Encoding.UTF8);
        }
        catch
        {
            return;
        }

        string scriptDir = Path.GetDirectoryName(normalizedFull) ?? rootWorldDir;

        IReadOnlyList<string> loads = CsxTemplateClassifier.ExtractLoadDirectives(normalizedFull, sourceText);
        foreach (string rawLoad in loads)
        {
            if (string.Equals(Path.GetFileName(rawLoad), "__Editor.csx", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string targetFull = Path.GetFullPath(Path.Combine(scriptDir, rawLoad));
            CollectInitResourcesFromScriptGraph(
                targetFull,
                rootWorldDir,
                targetInit,
                legacyCrossSections,
                visitedScripts,
                evaluator);
        }

        if (!sourceText.Contains("LoadList", StringComparison.Ordinal)
            && !sourceText.Contains("CrossSections", StringComparison.Ordinal)
            && !sourceText.Contains("LaneLayouts", StringComparison.Ordinal)
            && !sourceText.Contains("LaneTraffic", StringComparison.Ordinal))
        {
            return;
        }

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText);
        SyntaxNode root = tree.GetRoot();
        EvaluatingCsxValueResolver resolver = new(evaluator);

        foreach (SyntaxNode node in root.DescendantNodes())
        {
            if (node is VariableDeclaratorSyntax declarator
                && declarator.Initializer is not null
                && evaluator.TryEvalString(declarator.Initializer.Value, out string strVal))
            {
                evaluator.SetString(declarator.Identifier.ValueText, strVal, preferExistingScope: false);
                continue;
            }

            if (node is InvocationExpressionSyntax invocation)
            {
                InitCsxCodec.TryParseInvocation(
                    invocation,
                    resolver,
                    targetInit,
                    rawPath => ResolveScriptRelativeToWorldRoot(rawPath, scriptDir, rootWorldDir),
                    legacyCrossSections);
            }
        }
    }

    private static string ResolveScriptRelativeToWorldRoot(string rawPath, string scriptDir, string rootWorldDir)
    {
        string normalized = rawPath.Replace('\\', '/');
        if (Path.IsPathRooted(normalized))
        {
            return normalized;
        }

        string fullResolved = Path.GetFullPath(Path.Combine(scriptDir, normalized));
        return Path.GetRelativePath(rootWorldDir, fullResolved).Replace('\\', '/');
    }

    /// <summary>
    /// Imports all spline and/or junction templates defined in a hand-written (non-<c>&lt;editor-generated&gt;</c>)
    /// standalone <c>.csx</c> script into canonical documents.
    /// </summary>
    public static bool TryImportStandaloneTemplates(
        string templateFullPath,
        out IReadOnlyList<SplineTemplateDocument> splineDocs,
        out IReadOnlyList<JunctionTemplateDocument> junctionDocs,
        out IReadOnlyList<string> loadDirectives,
        out IReadOnlyList<ParseDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(templateFullPath);

        string fullPath = Path.GetFullPath(templateFullPath);
        string sourceText = File.ReadAllText(fullPath, Encoding.UTF8);
        CsxTemplateKind kind = CsxTemplateClassifier.Classify(sourceText);
        loadDirectives = CsxTemplateClassifier.ExtractLoadDirectives(fullPath, sourceText);
        splineDocs = Array.Empty<SplineTemplateDocument>();
        junctionDocs = Array.Empty<JunctionTemplateDocument>();

        List<ParseDiagnostic> diagList = new();
        diagnostics = diagList;

        if (kind == CsxTemplateKind.Unknown)
        {
            diagList.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                fullPath,
                1,
                1,
                "スプラインまたはジャンクションテンプレートの宣言（Network.Templates.CreateSpline / CreateJunction）が見つかりません。"));
            return false;
        }

        string baseDir = Path.GetDirectoryName(fullPath) ?? ".";
        WorldProject tempProject = new() { WorldDirectory = baseDir };
        CsxScriptImportEngine engine = new(baseDir, tempProject, diagList);
        engine.Execute(fullPath);

        List<SplineTemplateDocument> splines = tempProject.SplineTemplates.Values.ToList();
        List<JunctionTemplateDocument> junctions = tempProject.JunctionTemplates.Values.ToList();
        splineDocs = splines;
        junctionDocs = junctions;

        if (splines.Count == 0 && junctions.Count == 0)
        {
            diagList.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                fullPath,
                1,
                1,
                "ファイルからインポート可能なテンプレートを復元できませんでした。"));
            return false;
        }

        return true;
    }

    /// <summary>
    /// Imports a single hand-written (non-<c>&lt;editor-generated&gt;</c>) standalone template <c>.csx</c> script
    /// into a canonical <see cref="SplineTemplateDocument"/> or <see cref="JunctionTemplateDocument"/>.
    /// </summary>
    public static bool TryImportStandaloneTemplate(
        string templateFullPath,
        out CsxTemplateKind kind,
        out SplineTemplateDocument? splineDoc,
        out JunctionTemplateDocument? junctionDoc,
        out IReadOnlyList<string> loadDirectives,
        out IReadOnlyList<ParseDiagnostic> diagnostics)
    {
        splineDoc = null;
        junctionDoc = null;

        if (!TryImportStandaloneTemplates(
                templateFullPath,
                out IReadOnlyList<SplineTemplateDocument> splines,
                out IReadOnlyList<JunctionTemplateDocument> junctions,
                out loadDirectives,
                out diagnostics))
        {
            kind = CsxTemplateKind.Unknown;
            return false;
        }

        if (0 < splines.Count)
        {
            kind = CsxTemplateKind.SplineTemplate;
            splineDoc = splines[0];
            return true;
        }

        kind = CsxTemplateKind.JunctionTemplate;
        junctionDoc = junctions[0];
        return true;
    }
}
