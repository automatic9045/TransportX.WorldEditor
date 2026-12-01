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

/// <summary>
/// Result of loading a complete TransportX world folder into a <see cref="WorldProject"/>.
/// </summary>
public sealed record WorldProjectLoadResult(
    WorldProject Project,
    IReadOnlyList<ParseDiagnostic> Diagnostics);

/// <summary>
/// Result of saving modified or full files of a <see cref="WorldProject"/> to disk.
/// </summary>
public sealed record WorldProjectSaveResult(
    IReadOnlyList<string> WrittenFiles,
    IReadOnlyList<string> SkippedProtectedFiles,
    IReadOnlyList<ParseDiagnostic> Diagnostics);

/// <summary>
/// Result of reloading a single externally modified world file into an open <see cref="WorldProject"/>.
/// </summary>
public sealed record ExternalFileReloadResult(
    bool Handled,
    bool Reloaded,
    bool SkippedDirty,
    WorldFileKind Kind,
    string RelativePath,
    string? Message,
    IReadOnlyList<ParseDiagnostic> Diagnostics);

/// <summary>
/// Orchestrates loading and differential/protected saving of all TransportX world files
/// (WorldInfo XML, Manifest XML, canonical <c>.csx</c> files, asset TSVs, CrossSection/LaneLayout/Environment XMLs,
/// <c>__Editor.csx</c>, and <c>__Editor.json</c>).
/// </summary>
public static partial class WorldProjectStorage
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static WorldProjectLoadResult Load(string worldInfoPath)
    {
        ArgumentNullException.ThrowIfNull(worldInfoPath);

        string fullWorldInfoPath = Path.GetFullPath(worldInfoPath);
        string worldInfoDir = Path.GetDirectoryName(fullWorldInfoPath) ?? Directory.GetCurrentDirectory();

        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>();
        WorldProject project = new WorldProject
        {
            WorldInfoFilePath = fullWorldInfoPath,
            WorldDirectory = worldInfoDir,
        };

        if (!File.Exists(fullWorldInfoPath))
        {
            diagnostics.Add(new ParseDiagnostic(
                DiagnosticSeverity.Error,
                fullWorldInfoPath,
                1,
                1,
                $"ワールド情報ファイルが見つかりません: '{fullWorldInfoPath}'"));
            return new WorldProjectLoadResult(project, diagnostics);
        }

        string worldInfoText = File.ReadAllText(fullWorldInfoPath, Encoding.UTF8);
        (WorldInfoModel? worldInfo, IReadOnlyList<ParseDiagnostic> wiDiagnostics) = WorldInfoXmlSerializer.Parse(fullWorldInfoPath, worldInfoText);
        diagnostics.AddRange(wiDiagnostics);
        if (worldInfo is null)
        {
            return new WorldProjectLoadResult(project, diagnostics);
        }

        project.WorldInfo = worldInfo;
        string mainScriptRelArg = 0 < worldInfo.Args.Count ? worldInfo.Args[0] : "World.csx";
        string mainScriptFullPath = Path.GetFullPath(Path.Combine(worldInfoDir, mainScriptRelArg));
        string worldDir = Path.GetDirectoryName(mainScriptFullPath) ?? worldInfoDir;
        project.WorldDirectory = worldDir;

        string worldCsxRelPath = WorldProject.NormalizeRelativePath(Path.GetRelativePath(worldDir, mainScriptFullPath));
        project.Placement.RelativePath = worldCsxRelPath;

        string manifestFullPath = Path.ChangeExtension(mainScriptFullPath, ".manifest.xml");
        if (File.Exists(manifestFullPath))
        {
            string manifestText = File.ReadAllText(manifestFullPath, Encoding.UTF8);
            (ScriptManifestModel? manifest, IReadOnlyList<ParseDiagnostic> mfDiag) = ScriptManifestXmlSerializer.Parse(manifestFullPath, manifestText);
            diagnostics.AddRange(mfDiag);
            if (manifest is not null)
            {
                project.Manifest = manifest;
            }
        }

        string editorJsonPath = Path.Combine(worldDir, "__Editor.json");
        if (File.Exists(editorJsonPath))
        {
            string jsonText = File.ReadAllText(editorJsonPath, Encoding.UTF8);
            (EditorSidecarMetadata? sidecar, IReadOnlyList<ParseDiagnostic> jsonDiag) = EditorJsonSerializer.Parse(editorJsonPath, jsonText);
            diagnostics.AddRange(jsonDiag);
            if (sidecar is not null)
            {
                project.Sidecar = sidecar;
            }
        }

        IReadOnlyList<string> loadDirectives = Array.Empty<string>();
        if (File.Exists(mainScriptFullPath))
        {
            string worldCsxText = File.ReadAllText(mainScriptFullPath, Encoding.UTF8);
            (ParsedWorldCsx? parsedWorld, IReadOnlyList<ParseDiagnostic> worldDiag) = WorldCsxSerializer.Parse(mainScriptFullPath, worldCsxText, worldCsxRelPath);
            diagnostics.AddRange(worldDiag);

            if (parsedWorld is not null)
            {
                project.Placement = parsedWorld.Document;
                loadDirectives = parsedWorld.LoadDirectives;
            }
            else
            {
                project.ProtectedFiles.Add(worldCsxRelPath);
                CsxSlicedFile fallbackSlice = CsxMarkerSlicer.Slice(mainScriptFullPath, worldCsxText);
                loadDirectives = fallbackSlice.LoadDirectives;
                WorldCsxSerializer.PopulateFallback(worldCsxText, worldCsxRelPath, project.Placement);
            }
        }

        string initDir = worldDir;
        foreach (string rawLoad in loadDirectives)
        {
            string normalizedLoad = WorldProject.NormalizeRelativePath(rawLoad);
            if (string.Equals(Path.GetFileName(normalizedLoad), "__Editor.csx", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string targetFullPath = Path.GetFullPath(Path.Combine(worldDir, normalizedLoad));
            if (!File.Exists(targetFullPath))
            {
                project.Placement.ExtraLoadScripts.Add(normalizedLoad);
                continue;
            }

            string scriptText = File.ReadAllText(targetFullPath, Encoding.UTF8);
            if (CsxTemplateClassifier.LooksLikeInitScript(normalizedLoad, scriptText))
            {
                initDir = Path.GetDirectoryName(targetFullPath) ?? worldDir;
                (InitDocument? initDoc, IReadOnlyList<ParseDiagnostic> initDiag) = InitCsxSerializer.Parse(targetFullPath, scriptText, normalizedLoad);
                diagnostics.AddRange(initDiag);
                if (initDoc is not null)
                {
                    project.Init = initDoc;
                }
                else
                {
                    project.ProtectedFiles.Add(normalizedLoad);
                    InitCsxSerializer.PopulateFallback(scriptText, normalizedLoad, project.Init);
                }
            }
            else if (IsTemplatesLoadScript(normalizedLoad))
            {
                LoadTemplatesFromLoadScript(project, worldDir, targetFullPath, scriptText, diagnostics);
            }
            else
            {
                project.Placement.ExtraLoadScripts.Add(normalizedLoad);
            }
        }

        LoadInitResources(project, initDir, diagnostics);

        if (!string.IsNullOrEmpty(project.Placement.EnvironmentPath))
        {
            string envRel = WorldProject.NormalizeRelativePath(project.Placement.EnvironmentPath);
            string envFullPath = Path.GetFullPath(Path.Combine(worldDir, envRel));
            if (File.Exists(envFullPath))
            {
                string envXml = File.ReadAllText(envFullPath, Encoding.UTF8);
                (EnvironmentProfileDocument? envDoc, IReadOnlyList<ParseDiagnostic> envDiag) = EnvironmentProfileXmlSerializer.Parse(envRel, envFullPath, envXml);
                diagnostics.AddRange(envDiag);
                if (envDoc is not null)
                {
                    project.Environments[envRel] = envDoc;
                }
            }
        }

        return new WorldProjectLoadResult(project, diagnostics);
    }

    public static string BuildSplineTemplateRelativePath(string key) =>
        $"Templates/Splines/{RoslynCsxHelpers.SanitizeFileName(key, "Spline")}.csx";

    public static string BuildJunctionTemplateRelativePath(string key) =>
        $"Templates/Junctions/{RoslynCsxHelpers.SanitizeFileName(key, "Junction")}.csx";

    public static string GetSplineTemplateRelativePath(SplineTemplateDocument splineTpl)
    {
        ArgumentNullException.ThrowIfNull(splineTpl);
        return string.IsNullOrEmpty(splineTpl.RelativePath)
            ? BuildSplineTemplateRelativePath(splineTpl.Key)
            : WorldProject.NormalizeRelativePath(splineTpl.RelativePath);
    }

    public static string GetJunctionTemplateRelativePath(JunctionTemplateDocument junctionTpl)
    {
        ArgumentNullException.ThrowIfNull(junctionTpl);
        return string.IsNullOrEmpty(junctionTpl.RelativePath)
            ? BuildJunctionTemplateRelativePath(junctionTpl.Key)
            : WorldProject.NormalizeRelativePath(junctionTpl.RelativePath);
    }

    public static string GenerateInitCsx(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        string fullPath = Path.Combine(
            project.WorldDirectory,
            WorldProject.NormalizeRelativePath(project.Init.RelativePath));
        string initToEditorRel = GetRelativeScriptLoadPath(
            fullPath,
            Path.Combine(project.WorldDirectory, "__Editor.csx"));
        return InitCsxSerializer.Generate(project.Init, initToEditorRel);
    }

    public static string GenerateSplineTemplateCsx(WorldProject project, SplineTemplateDocument splineTpl)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(splineTpl);
        string relPath = GetSplineTemplateRelativePath(splineTpl);
        string fullPath = Path.Combine(project.WorldDirectory, relPath);
        string toEditorRel = GetRelativeScriptLoadPath(
            fullPath,
            Path.Combine(project.WorldDirectory, "__Editor.csx"));
        return SplineTemplateCsxSerializer.Generate(splineTpl, toEditorRel);
    }

    public static string GenerateJunctionTemplateCsx(WorldProject project, JunctionTemplateDocument junctionTpl)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(junctionTpl);
        string relPath = GetJunctionTemplateRelativePath(junctionTpl);
        string fullPath = Path.Combine(project.WorldDirectory, relPath);
        string toEditorRel = GetRelativeScriptLoadPath(
            fullPath,
            Path.Combine(project.WorldDirectory, "__Editor.csx"));
        return JunctionTemplateCsxSerializer.Generate(junctionTpl, toEditorRel);
    }

    public const string TemplatesLoadRelativePath = "Templates/Load.csx";

    public static string GenerateTemplatesLoadCsx(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        string templatesLoadFull = Path.Combine(project.WorldDirectory, TemplatesLoadRelativePath);
        string toEditorRel = GetRelativeScriptLoadPath(
            templatesLoadFull,
            Path.Combine(project.WorldDirectory, "__Editor.csx"));

        StringBuilder sb = new();
        sb.Append("#load ").Append(RoslynCsxHelpers.FormatStringLiteral(toEditorRel)).Append('\n');

        foreach (SplineTemplateDocument st in project.SplineTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            string tplFull = Path.Combine(project.WorldDirectory, GetSplineTemplateRelativePath(st));
            string tplRel = GetRelativeScriptLoadPath(templatesLoadFull, tplFull);
            sb.Append("#load ").Append(RoslynCsxHelpers.FormatStringLiteral(tplRel)).Append('\n');
        }

        foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            string tplFull = Path.Combine(project.WorldDirectory, GetJunctionTemplateRelativePath(jt));
            string tplRel = GetRelativeScriptLoadPath(templatesLoadFull, tplFull);
            sb.Append("#load ").Append(RoslynCsxHelpers.FormatStringLiteral(tplRel)).Append('\n');
        }

        return sb.ToString();
    }

    public static string GenerateWorldCsx(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        string initRel = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        return WorldCsxSerializer.Generate(project.Placement, [TemplatesLoadRelativePath], "__Editor.csx", initRel);
    }

    private static string GetRelativeScriptLoadPath(string fromFilePath, string targetFilePath)
    {
        string fromDir = Path.GetDirectoryName(fromFilePath) ?? ".";
        return Path.GetRelativePath(fromDir, targetFilePath).Replace('\\', '/');
    }

    internal static void WriteUtf8File(string fullPath, string content)
    {
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, content, Utf8NoBom);
    }

    internal static void LoadInitResources(WorldProject project, string initDir, List<ParseDiagnostic> diagnostics)
    {
        foreach (AssetListLoadReference modelRef in project.Init.ModelLists)
        {
            string fullPath = Path.GetFullPath(Path.Combine(initDir, modelRef.RelativePath));
            string worldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, fullPath));
            if (!File.Exists(fullPath))
            {
                diagnostics.Add(new ParseDiagnostic(DiagnosticSeverity.Error, fullPath, 1, 1, $"モデルリスト '{fullPath}' が見つかりません。"));
                continue;
            }

            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            (ModelListDocument? listDoc, IReadOnlyList<ParseDiagnostic> diag) = ModelListSerializer.Parse(modelRef.BundleKey, worldRel, fullPath, text);
            diagnostics.AddRange(diag);
            if (listDoc is not null)
            {
                project.ModelLists[worldRel] = listDoc;
            }
        }

        foreach (AssetListLoadReference soundRef in project.Init.SoundLists)
        {
            string fullPath = Path.GetFullPath(Path.Combine(initDir, soundRef.RelativePath));
            string worldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, fullPath));
            if (!File.Exists(fullPath))
            {
                diagnostics.Add(new ParseDiagnostic(DiagnosticSeverity.Error, fullPath, 1, 1, $"サウンドリスト '{fullPath}' が見つかりません。"));
                continue;
            }

            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            (SoundListDocument? listDoc, IReadOnlyList<ParseDiagnostic> diag) = SoundListSerializer.Parse(soundRef.BundleKey, worldRel, fullPath, text);
            diagnostics.AddRange(diag);
            if (listDoc is not null)
            {
                project.SoundLists[worldRel] = listDoc;
            }
        }

        foreach (string csListPath in project.Init.CrossSectionLists)
        {
            string fullPath = Path.GetFullPath(Path.Combine(initDir, csListPath));
            string worldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, fullPath));
            if (!File.Exists(fullPath))
            {
                diagnostics.Add(new ParseDiagnostic(DiagnosticSeverity.Error, fullPath, 1, 1, $"断面リスト '{fullPath}' が見つかりません。"));
                continue;
            }

            string text = File.ReadAllText(fullPath, Encoding.UTF8);
            (CrossSectionListDocument? listDoc, IReadOnlyList<ParseDiagnostic> diag) = CrossSectionListSerializer.Parse(worldRel, fullPath, text);
            diagnostics.AddRange(diag);
            if (listDoc is not null)
            {
                project.CrossSectionLists[worldRel] = listDoc;
                LoadCrossSectionsFromList(project, listDoc, diagnostics);
            }
        }

        foreach (ResourceLoadReference layoutRef in project.Init.LaneLayouts)
        {
            string fullPath = Path.GetFullPath(Path.Combine(initDir, layoutRef.RelativePath));
            string worldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, fullPath));
            if (!File.Exists(fullPath))
            {
                diagnostics.Add(new ParseDiagnostic(DiagnosticSeverity.Error, fullPath, 1, 1, $"LaneLayout ファイル '{fullPath}' が見つかりません。"));
                continue;
            }

            string xml = File.ReadAllText(fullPath, Encoding.UTF8);
            (LaneLayoutDocument? llDoc, IReadOnlyList<ParseDiagnostic> diag) = LaneLayoutXmlSerializer.Parse(layoutRef.Key, worldRel, fullPath, xml);
            diagnostics.AddRange(diag);
            if (llDoc is not null)
            {
                project.LaneLayouts[llDoc.Key] = llDoc;
            }
        }

        PopulateOppositionLaneLayouts(project, diagnostics);
    }

    internal static void PopulateOppositionLaneLayouts(WorldProject project, List<ParseDiagnostic> diagnostics)
    {
        string initFullPath = Path.Combine(
            project.WorldDirectory,
            WorldProject.NormalizeRelativePath(project.Init.RelativePath));

        foreach (LaneLayoutOppositionReference oppRef in project.Init.LaneLayoutOppositions)
        {
            if (string.IsNullOrWhiteSpace(oppRef.Key) || string.IsNullOrWhiteSpace(oppRef.BaseKey))
            {
                continue;
            }

            if (!project.LaneLayouts.TryGetValue(oppRef.BaseKey, out LaneLayoutDocument? baseLayout))
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    initFullPath,
                    1,
                    1,
                    $"反転進路レイアウト '{oppRef.Key}' の参照元 '{oppRef.BaseKey}' が見つかりません。"));
                continue;
            }

            LaneLayoutDocument oppDoc = baseLayout.CreateOpposition(oppRef.Key, string.Empty);
            oppDoc.OppositionBaseKey = oppRef.BaseKey;
            project.LaneLayouts[oppRef.Key] = oppDoc;
        }
    }

    public static string GetListDirectory(string worldDirectory, string listRelativePath)
    {
        ArgumentNullException.ThrowIfNull(worldDirectory);
        ArgumentNullException.ThrowIfNull(listRelativePath);

        string listFullPath = Path.GetFullPath(Path.Combine(worldDirectory, WorldProject.NormalizeRelativePath(listRelativePath)));
        return Path.GetDirectoryName(listFullPath) ?? Path.GetFullPath(worldDirectory);
    }

    internal static void LoadCrossSectionsFromList(
        WorldProject project,
        CrossSectionListDocument listDoc,
        List<ParseDiagnostic> diagnostics)
    {
        string listDir = GetListDirectory(project.WorldDirectory, listDoc.RelativePath);
        foreach (CrossSectionListEntry entry in listDoc.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.RelativePath))
            {
                continue;
            }

            string xmlFullPath = Path.GetFullPath(Path.Combine(listDir, entry.RelativePath));
            string xmlWorldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, xmlFullPath));
            if (!File.Exists(xmlFullPath))
            {
                diagnostics.Add(new ParseDiagnostic(DiagnosticSeverity.Error, xmlFullPath, 1, 1, $"CrossSection ファイル '{xmlFullPath}' が見つかりません。"));
                continue;
            }

            string xml = File.ReadAllText(xmlFullPath, Encoding.UTF8);
            (CrossSectionDocument? csDoc, IReadOnlyList<ParseDiagnostic> csDiag) = CrossSectionXmlSerializer.Parse(entry.Key, xmlWorldRel, xmlFullPath, xml);
            diagnostics.AddRange(csDiag);
            if (csDoc is not null)
            {
                project.CrossSections[csDoc.Key] = csDoc;
            }
        }
    }

    private static void LoadTemplatesFromLoadScript(
        WorldProject project,
        string worldDir,
        string loadScriptFullPath,
        string loadScriptText,
        List<ParseDiagnostic> diagnostics)
    {
        string loadScriptDir = Path.GetDirectoryName(loadScriptFullPath) ?? worldDir;
        CsxSlicedFile sliced = CsxMarkerSlicer.Slice(loadScriptFullPath, loadScriptText);
        foreach (string rawLoad in sliced.LoadDirectives)
        {
            string normalizedRaw = WorldProject.NormalizeRelativePath(rawLoad);
            if (string.Equals(Path.GetFileName(normalizedRaw), "__Editor.csx", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string tplFullPath = Path.GetFullPath(Path.Combine(loadScriptDir, normalizedRaw));
            string tplWorldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(worldDir, tplFullPath));
            if (!File.Exists(tplFullPath))
            {
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    tplFullPath,
                    1,
                    1,
                    $"テンプレートファイル '{tplWorldRel}' が見つかりません。"));
                continue;
            }

            string tplText = File.ReadAllText(tplFullPath, Encoding.UTF8);
            CsxTemplateKind templateKind = CsxTemplateClassifier.ClassifyWithPathHint(tplWorldRel, tplText);
            if (templateKind == CsxTemplateKind.SplineTemplate)
            {
                (SplineTemplateDocument? tpl, IReadOnlyList<ParseDiagnostic> tplDiag) = SplineTemplateCsxSerializer.Parse(tplFullPath, tplText, tplWorldRel);
                diagnostics.AddRange(tplDiag);
                if (tpl is not null)
                {
                    project.SplineTemplates[tpl.Key] = tpl;
                }
                else
                {
                    project.ProtectedFiles.Add(tplWorldRel);
                }
            }
            else if (templateKind == CsxTemplateKind.JunctionTemplate)
            {
                (JunctionTemplateDocument? tpl, IReadOnlyList<ParseDiagnostic> tplDiag) = JunctionTemplateCsxSerializer.Parse(tplFullPath, tplText, tplWorldRel);
                diagnostics.AddRange(tplDiag);
                if (tpl is not null)
                {
                    project.JunctionTemplates[tpl.Key] = tpl;
                }
                else
                {
                    project.ProtectedFiles.Add(tplWorldRel);
                }
            }
            else
            {
                project.ProtectedFiles.Add(tplWorldRel);
                diagnostics.Add(new ParseDiagnostic(
                    DiagnosticSeverity.Error,
                    tplFullPath,
                    1,
                    1,
                    $"'{tplWorldRel}' は有効な SplineTemplate / JunctionTemplate スクリプトとして認識できませんでした。"));
            }
        }
    }

    private static bool IsTemplatesLoadScript(string normalizedLoad)
    {
        return string.Equals(normalizedLoad, TemplatesLoadRelativePath, StringComparison.OrdinalIgnoreCase);
    }
}
