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
public static class WorldProjectStorage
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
            if (IsInitScript(normalizedLoad, scriptText))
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

    public static WorldProjectSaveResult Save(WorldProject project, bool dirtyOnly = true)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<WorldFileTarget> targets = dirtyOnly
            ? ExpandTargetsForDirtySave(project)
            : CollectAllTargets(project, scriptsAndMetadataOnly: false);

        return SaveTargets(project, targets);
    }

    internal static WorldProjectSaveResult SaveCanonicalScriptsAndMetadataOnly(WorldProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<WorldFileTarget> targets = CollectAllTargets(project, scriptsAndMetadataOnly: true);
        return SaveTargets(project, targets);
    }

    private static WorldProjectSaveResult SaveTargets(WorldProject project, List<WorldFileTarget> targets)
    {
        List<string> writtenFiles = new List<string>();
        List<string> skippedProtected = new List<string>();
        List<ParseDiagnostic> diagnostics = new List<ParseDiagnostic>();

        foreach (WorldFileTarget target in targets)
        {
            string normalizedRel = WorldProject.NormalizeRelativePath(target.RelativePath);
            if (target.Kind != WorldFileKind.WorldInfo && project.IsProtected(normalizedRel))
            {
                if (!skippedProtected.Contains(normalizedRel, StringComparer.OrdinalIgnoreCase))
                {
                    skippedProtected.Add(normalizedRel);
                    diagnostics.Add(new ParseDiagnostic(
                        DiagnosticSeverity.Warning,
                        Path.Combine(project.WorldDirectory, normalizedRel),
                        1,
                        1,
                        $"ファイル '{normalizedRel}' は <editor-generated> パースエラーのため ProtectedReadOnly 状態にあり、上書き保存をスキップしました。"));
                }

                continue;
            }

            if (TryWriteTarget(project, target, out string? fullPathWritten))
            {
                if (fullPathWritten is not null)
                {
                    writtenFiles.Add(fullPathWritten);
                }

                project.DirtyFiles.Remove(target);
            }
        }

        // Remove dirty markers for resource targets that were deleted from the project (e.g. LaneLayout/ModelList removal)
        List<WorldFileTarget> remainingDirty = new List<WorldFileTarget>(project.DirtyFiles);
        foreach (WorldFileTarget dirtyTarget in remainingDirty)
        {
            string normalizedRel = WorldProject.NormalizeRelativePath(dirtyTarget.RelativePath);
            if (dirtyTarget.Kind != WorldFileKind.WorldInfo && project.IsProtected(normalizedRel))
            {
                continue;
            }

            if (!IsResourcePresentInProject(project, dirtyTarget))
            {
                project.DirtyFiles.Remove(dirtyTarget);
            }
        }

        return new WorldProjectSaveResult(writtenFiles, skippedProtected, diagnostics);
    }

    private static bool IsResourcePresentInProject(WorldProject project, WorldFileTarget target)
    {
        string normalizedRel = WorldProject.NormalizeRelativePath(target.RelativePath);
        return target.Kind switch
        {
            WorldFileKind.ModelsTxt => project.ModelLists.Values.Any(
                m => string.Equals(WorldProject.NormalizeRelativePath(m.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.SoundsTxt => project.SoundLists.Values.Any(
                s => string.Equals(WorldProject.NormalizeRelativePath(s.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.CrossSectionsTxt => project.CrossSectionLists.Values.Any(
                c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.LaneLayoutXml => project.LaneLayouts.Values.Any(
                l => string.Equals(WorldProject.NormalizeRelativePath(l.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.CrossSectionXml => project.CrossSections.Values.Any(
                c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.EnvironmentXml => project.Environments.Values.Any(
                e => string.Equals(WorldProject.NormalizeRelativePath(e.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.SplineTemplateCsx => project.SplineTemplates.Values.Any(
                t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            WorldFileKind.JunctionTemplateCsx => project.JunctionTemplates.Values.Any(
                t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase)),
            _ => true,
        };
    }

    private static List<WorldFileTarget> ExpandTargetsForDirtySave(WorldProject project)
    {
        List<WorldFileTarget> list = new List<WorldFileTarget>(project.DirtyFiles);
        bool manifestDirty = list.Any(t => t.Kind == WorldFileKind.Manifest);
        bool hasEditorCsx = list.Any(t => t.Kind == WorldFileKind.EditorCsx);
        if (manifestDirty && !hasEditorCsx)
        {
            list.Add(new WorldFileTarget(WorldFileKind.EditorCsx, "__Editor.csx"));
        }

        return list;
    }

    private static List<WorldFileTarget> CollectAllTargets(WorldProject project, bool scriptsAndMetadataOnly)
    {
        List<WorldFileTarget> list = new List<WorldFileTarget>();

        if (!string.IsNullOrEmpty(project.WorldInfoFilePath))
        {
            list.Add(new WorldFileTarget(WorldFileKind.WorldInfo, Path.GetFileName(project.WorldInfoFilePath)));
        }

        string manifestRel = WorldProject.NormalizeRelativePath(
            Path.ChangeExtension(project.Placement.RelativePath, ".manifest.xml"));
        list.Add(new WorldFileTarget(WorldFileKind.Manifest, manifestRel));
        list.Add(new WorldFileTarget(WorldFileKind.EditorCsx, "__Editor.csx"));
        list.Add(new WorldFileTarget(WorldFileKind.EditorJson, "__Editor.json"));

        if (!scriptsAndMetadataOnly)
        {
            foreach (ModelListDocument modelList in project.ModelLists.Values)
            {
                list.Add(new WorldFileTarget(WorldFileKind.ModelsTxt, WorldProject.NormalizeRelativePath(modelList.RelativePath)));
            }

            foreach (SoundListDocument soundList in project.SoundLists.Values)
            {
                list.Add(new WorldFileTarget(WorldFileKind.SoundsTxt, WorldProject.NormalizeRelativePath(soundList.RelativePath)));
            }

            foreach (CrossSectionListDocument csList in project.CrossSectionLists.Values)
            {
                list.Add(new WorldFileTarget(WorldFileKind.CrossSectionsTxt, WorldProject.NormalizeRelativePath(csList.RelativePath)));
            }

            foreach (LaneLayoutDocument layout in project.LaneLayouts.Values)
            {
                if (layout.IsOppositionDerived || string.IsNullOrEmpty(layout.RelativePath))
                {
                    continue;
                }

                list.Add(new WorldFileTarget(WorldFileKind.LaneLayoutXml, WorldProject.NormalizeRelativePath(layout.RelativePath)));
            }

            foreach (CrossSectionDocument cs in project.CrossSections.Values)
            {
                list.Add(new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(cs.RelativePath)));
            }

            foreach (EnvironmentProfileDocument env in project.Environments.Values)
            {
                list.Add(new WorldFileTarget(WorldFileKind.EnvironmentXml, WorldProject.NormalizeRelativePath(env.RelativePath)));
            }
        }

        list.Add(new WorldFileTarget(WorldFileKind.InitCsx, WorldProject.NormalizeRelativePath(project.Init.RelativePath)));

        foreach (SplineTemplateDocument splineTpl in project.SplineTemplates.Values)
        {
            if (string.IsNullOrEmpty(splineTpl.RelativePath))
            {
                splineTpl.RelativePath = BuildSplineTemplateRelativePath(splineTpl.Key);
            }

            list.Add(new WorldFileTarget(WorldFileKind.SplineTemplateCsx, WorldProject.NormalizeRelativePath(splineTpl.RelativePath)));
        }

        foreach (JunctionTemplateDocument junctionTpl in project.JunctionTemplates.Values)
        {
            if (string.IsNullOrEmpty(junctionTpl.RelativePath))
            {
                junctionTpl.RelativePath = BuildJunctionTemplateRelativePath(junctionTpl.Key);
            }

            list.Add(new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, WorldProject.NormalizeRelativePath(junctionTpl.RelativePath)));
        }

        list.Add(new WorldFileTarget(WorldFileKind.TemplatesLoadCsx, TemplatesLoadRelativePath));
        list.Add(new WorldFileTarget(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath)));
        return list;
    }

    private static bool TryWriteTarget(WorldProject project, WorldFileTarget target, out string? fullPathWritten)
    {
        fullPathWritten = null;
        string normalizedRel = WorldProject.NormalizeRelativePath(target.RelativePath);

        switch (target.Kind)
        {
            case WorldFileKind.WorldInfo:
                if (string.IsNullOrEmpty(project.WorldInfoFilePath))
                {
                    return false;
                }

                WriteUtf8File(project.WorldInfoFilePath, WorldInfoXmlSerializer.Generate(project.WorldInfo));
                fullPathWritten = project.WorldInfoFilePath;
                return true;

            case WorldFileKind.Manifest:
                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, ScriptManifestXmlSerializer.Generate(project.Manifest));
                return true;

            case WorldFileKind.EditorCsx:
                fullPathWritten = Path.Combine(project.WorldDirectory, "__Editor.csx");
                WriteUtf8File(fullPathWritten, EditorCsxGenerator.Generate(project.Manifest));
                return true;

            case WorldFileKind.EditorJson:
                fullPathWritten = Path.Combine(project.WorldDirectory, "__Editor.json");
                WriteUtf8File(fullPathWritten, EditorJsonSerializer.Generate(project.Sidecar));
                return true;

            case WorldFileKind.ModelsTxt:
                ModelListDocument? modelList = project.ModelLists.Values.FirstOrDefault(
                    m => string.Equals(WorldProject.NormalizeRelativePath(m.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (modelList is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, ModelListSerializer.Generate(modelList));
                return true;

            case WorldFileKind.SoundsTxt:
                SoundListDocument? soundList = project.SoundLists.Values.FirstOrDefault(
                    s => string.Equals(WorldProject.NormalizeRelativePath(s.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (soundList is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, SoundListSerializer.Generate(soundList));
                return true;

            case WorldFileKind.CrossSectionsTxt:
                CrossSectionListDocument? csList = project.CrossSectionLists.Values.FirstOrDefault(
                    c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (csList is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, CrossSectionListSerializer.Generate(csList));
                return true;

            case WorldFileKind.LaneLayoutXml:
                LaneLayoutDocument? layout = project.LaneLayouts.Values.FirstOrDefault(
                    l => !l.IsOppositionDerived
                        && !string.IsNullOrEmpty(l.RelativePath)
                        && string.Equals(WorldProject.NormalizeRelativePath(l.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (layout is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, LaneLayoutXmlSerializer.Generate(layout));
                return true;

            case WorldFileKind.CrossSectionXml:
                CrossSectionDocument? crossSection = project.CrossSections.Values.FirstOrDefault(
                    c => string.Equals(WorldProject.NormalizeRelativePath(c.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (crossSection is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, CrossSectionXmlSerializer.Generate(crossSection));
                return true;

            case WorldFileKind.EnvironmentXml:
                EnvironmentProfileDocument? env = project.Environments.Values.FirstOrDefault(
                    e => string.Equals(WorldProject.NormalizeRelativePath(e.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (env is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, EnvironmentProfileXmlSerializer.Generate(env));
                return true;

            case WorldFileKind.InitCsx:
                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, GenerateInitCsx(project));
                return true;

            case WorldFileKind.SplineTemplateCsx:
                SplineTemplateDocument? splineTpl = project.SplineTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (splineTpl is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, GenerateSplineTemplateCsx(project, splineTpl));
                return true;

            case WorldFileKind.JunctionTemplateCsx:
                JunctionTemplateDocument? junctionTpl = project.JunctionTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase));
                if (junctionTpl is null)
                {
                    return false;
                }

                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, GenerateJunctionTemplateCsx(project, junctionTpl));
                return true;

            case WorldFileKind.TemplatesLoadCsx:
                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, GenerateTemplatesLoadCsx(project));
                return true;

            case WorldFileKind.WorldCsx:
                fullPathWritten = Path.Combine(project.WorldDirectory, normalizedRel);
                WriteUtf8File(fullPathWritten, GenerateWorldCsx(project));
                return true;

            default:
                return false;
        }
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

    public static ExternalFileReloadResult ReloadExternalFile(WorldProject project, string fullPath)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(fullPath);

        string normalizedFull = Path.GetFullPath(fullPath);
        if (!string.IsNullOrWhiteSpace(project.WorldInfoFilePath)
            && string.Equals(normalizedFull, Path.GetFullPath(project.WorldInfoFilePath), StringComparison.OrdinalIgnoreCase))
        {
            string worldInfoRel = Path.GetFileName(project.WorldInfoFilePath);
            if (IsFileDirty(project, WorldFileKind.WorldInfo, worldInfoRel))
            {
                return new ExternalFileReloadResult(
                    true,
                    false,
                    true,
                    WorldFileKind.WorldInfo,
                    worldInfoRel,
                    $"未保存の変更があるため '{worldInfoRel}' の自動反映をスキップしました。",
                    Array.Empty<ParseDiagnostic>());
            }

            if (!File.Exists(normalizedFull))
            {
                return new ExternalFileReloadResult(
                    true,
                    false,
                    false,
                    WorldFileKind.WorldInfo,
                    worldInfoRel,
                    $"外部で '{worldInfoRel}' が削除または移動されました。",
                    Array.Empty<ParseDiagnostic>());
            }

            string wiText = File.ReadAllText(normalizedFull, Encoding.UTF8);
            (WorldInfoModel? wi, IReadOnlyList<ParseDiagnostic> wiDiag) = WorldInfoXmlSerializer.Parse(normalizedFull, wiText);
            if (wi is not null)
            {
                project.WorldInfo = wi;
            }

            return new ExternalFileReloadResult(true, true, false, WorldFileKind.WorldInfo, worldInfoRel, null, wiDiag);
        }

        if (string.IsNullOrWhiteSpace(project.WorldDirectory))
        {
            return new ExternalFileReloadResult(false, false, false, WorldFileKind.WorldCsx, string.Empty, null, Array.Empty<ParseDiagnostic>());
        }

        string worldDirFull = Path.GetFullPath(project.WorldDirectory);
        string relRaw = Path.GetRelativePath(worldDirFull, normalizedFull);
        if (Path.IsPathRooted(relRaw) || relRaw.StartsWith("..", StringComparison.Ordinal))
        {
            return new ExternalFileReloadResult(false, false, false, WorldFileKind.WorldCsx, string.Empty, null, Array.Empty<ParseDiagnostic>());
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relRaw);
        if (string.Equals(Path.GetFileName(normalizedRel), "__Editor.csx", StringComparison.OrdinalIgnoreCase))
        {
            return new ExternalFileReloadResult(false, false, false, WorldFileKind.EditorCsx, normalizedRel, null, Array.Empty<ParseDiagnostic>());
        }

        if (!TryIdentifyWorldFile(project, normalizedRel, out WorldFileKind kind, out string? existingDictKey))
        {
            return new ExternalFileReloadResult(false, false, false, WorldFileKind.WorldCsx, normalizedRel, null, Array.Empty<ParseDiagnostic>());
        }

        if (IsFileDirty(project, kind, normalizedRel))
        {
            return new ExternalFileReloadResult(
                true,
                false,
                true,
                kind,
                normalizedRel,
                $"未保存の変更があるため '{normalizedRel}' の自動反映をスキップしました。",
                Array.Empty<ParseDiagnostic>());
        }

        if (!File.Exists(normalizedFull))
        {
            return new ExternalFileReloadResult(
                true,
                false,
                false,
                kind,
                normalizedRel,
                $"外部で '{normalizedRel}' が削除または移動されました。",
                Array.Empty<ParseDiagnostic>());
        }

        string content = File.ReadAllText(normalizedFull, Encoding.UTF8);
        List<ParseDiagnostic> diagnostics = new();

        switch (kind)
        {
            case WorldFileKind.TemplatesLoadCsx:
                project.SplineTemplates.Clear();
                project.JunctionTemplates.Clear();
                LoadTemplatesFromLoadScript(project, worldDirFull, normalizedFull, content, diagnostics);
                break;

            case WorldFileKind.WorldCsx:
                (ParsedWorldCsx? parsedWorld, IReadOnlyList<ParseDiagnostic> worldDiag) = WorldCsxSerializer.Parse(normalizedFull, content, normalizedRel);
                diagnostics.AddRange(worldDiag);
                if (parsedWorld is not null)
                {
                    project.ProtectedFiles.Remove(normalizedRel);
                    project.Placement = parsedWorld.Document;
                }
                else
                {
                    project.ProtectedFiles.Add(normalizedRel);
                    WorldCsxSerializer.PopulateFallback(content, normalizedRel, project.Placement);
                }
                break;

            case WorldFileKind.InitCsx:
                (InitDocument? initDoc, IReadOnlyList<ParseDiagnostic> initDiag) = InitCsxSerializer.Parse(normalizedFull, content, normalizedRel);
                diagnostics.AddRange(initDiag);
                if (initDoc is not null)
                {
                    project.ProtectedFiles.Remove(normalizedRel);
                    project.Init = initDoc;
                    string initDir = Path.GetDirectoryName(normalizedFull) ?? worldDirFull;
                    LoadInitResources(project, initDir, diagnostics);
                }
                else
                {
                    project.ProtectedFiles.Add(normalizedRel);
                    InitCsxSerializer.PopulateFallback(content, normalizedRel, project.Init);
                }
                break;

            case WorldFileKind.Manifest:
                (ScriptManifestModel? manifest, IReadOnlyList<ParseDiagnostic> mfDiag) = ScriptManifestXmlSerializer.Parse(normalizedFull, content);
                diagnostics.AddRange(mfDiag);
                if (manifest is not null)
                {
                    project.Manifest = manifest;
                }
                break;

            case WorldFileKind.EditorJson:
                (EditorSidecarMetadata? sidecar, IReadOnlyList<ParseDiagnostic> jsonDiag) = EditorJsonSerializer.Parse(normalizedFull, content);
                diagnostics.AddRange(jsonDiag);
                if (sidecar is not null)
                {
                    project.Sidecar = sidecar;
                }
                break;

            case WorldFileKind.ModelsTxt:
                string? modelBundle = existingDictKey is not null && project.ModelLists.TryGetValue(existingDictKey, out ModelListDocument? curModelList)
                    ? curModelList.BundleKey
                    : null;
                (ModelListDocument? nextModels, IReadOnlyList<ParseDiagnostic> modelDiag) = ModelListSerializer.Parse(modelBundle, normalizedRel, normalizedFull, content);
                diagnostics.AddRange(modelDiag);
                if (nextModels is not null)
                {
                    string storeKey = existingDictKey ?? normalizedRel;
                    project.ModelLists[storeKey] = nextModels;
                }
                break;

            case WorldFileKind.SoundsTxt:
                string? soundBundle = existingDictKey is not null && project.SoundLists.TryGetValue(existingDictKey, out SoundListDocument? curSoundList)
                    ? curSoundList.BundleKey
                    : null;
                (SoundListDocument? nextSounds, IReadOnlyList<ParseDiagnostic> soundDiag) = SoundListSerializer.Parse(soundBundle, normalizedRel, normalizedFull, content);
                diagnostics.AddRange(soundDiag);
                if (nextSounds is not null)
                {
                    string storeKey = existingDictKey ?? normalizedRel;
                    project.SoundLists[storeKey] = nextSounds;
                }
                break;

            case WorldFileKind.CrossSectionsTxt:
                (CrossSectionListDocument? nextCrossSectionList, IReadOnlyList<ParseDiagnostic> csListDiag) =
                    CrossSectionListSerializer.Parse(normalizedRel, normalizedFull, content);
                diagnostics.AddRange(csListDiag);
                if (nextCrossSectionList is not null)
                {
                    string storeKey = existingDictKey ?? normalizedRel;
                    project.CrossSectionLists[storeKey] = nextCrossSectionList;
                    SyncCrossSectionsFromListsOnReload(project, diagnostics);
                }
                break;

            case WorldFileKind.EnvironmentXml:
                (EnvironmentProfileDocument? nextEnv, IReadOnlyList<ParseDiagnostic> envDiag) = EnvironmentProfileXmlSerializer.Parse(normalizedRel, normalizedFull, content);
                diagnostics.AddRange(envDiag);
                if (nextEnv is not null)
                {
                    string storeKey = existingDictKey ?? normalizedRel;
                    project.Environments[storeKey] = nextEnv;
                }
                break;

            case WorldFileKind.LaneLayoutXml:
                string laneKey = existingDictKey ?? Path.GetFileNameWithoutExtension(normalizedRel);
                (LaneLayoutDocument? nextLane, IReadOnlyList<ParseDiagnostic> laneDiag) = LaneLayoutXmlSerializer.Parse(laneKey, normalizedRel, normalizedFull, content);
                diagnostics.AddRange(laneDiag);
                if (nextLane is not null)
                {
                    project.LaneLayouts[laneKey] = nextLane;
                    PopulateOppositionLaneLayouts(project, diagnostics);
                }
                break;

            case WorldFileKind.CrossSectionXml:
                string csKey = existingDictKey ?? Path.GetFileNameWithoutExtension(normalizedRel);
                (CrossSectionDocument? nextCs, IReadOnlyList<ParseDiagnostic> csDiag) = CrossSectionXmlSerializer.Parse(csKey, normalizedRel, normalizedFull, content);
                diagnostics.AddRange(csDiag);
                if (nextCs is not null)
                {
                    project.CrossSections[csKey] = nextCs;
                }
                break;

            case WorldFileKind.SplineTemplateCsx:
                (SplineTemplateDocument? nextSplineTpl, IReadOnlyList<ParseDiagnostic> stDiag) = SplineTemplateCsxSerializer.Parse(normalizedFull, content, normalizedRel);
                diagnostics.AddRange(stDiag);
                if (nextSplineTpl is not null)
                {
                    project.ProtectedFiles.Remove(normalizedRel);
                    if (existingDictKey is not null && !string.Equals(existingDictKey, nextSplineTpl.Key, StringComparison.Ordinal))
                    {
                        project.SplineTemplates.Remove(existingDictKey);
                    }

                    project.SplineTemplates[nextSplineTpl.Key] = nextSplineTpl;
                }
                else
                {
                    project.ProtectedFiles.Add(normalizedRel);
                }
                break;

            case WorldFileKind.JunctionTemplateCsx:
                (JunctionTemplateDocument? nextJunctionTpl, IReadOnlyList<ParseDiagnostic> jtDiag) = JunctionTemplateCsxSerializer.Parse(normalizedFull, content, normalizedRel);
                diagnostics.AddRange(jtDiag);
                if (nextJunctionTpl is not null)
                {
                    project.ProtectedFiles.Remove(normalizedRel);
                    if (existingDictKey is not null && !string.Equals(existingDictKey, nextJunctionTpl.Key, StringComparison.Ordinal))
                    {
                        project.JunctionTemplates.Remove(existingDictKey);
                    }

                    project.JunctionTemplates[nextJunctionTpl.Key] = nextJunctionTpl;
                }
                else
                {
                    project.ProtectedFiles.Add(normalizedRel);
                }
                break;

            default:
                return new ExternalFileReloadResult(false, false, false, kind, normalizedRel, null, Array.Empty<ParseDiagnostic>());
        }

        return new ExternalFileReloadResult(true, true, false, kind, normalizedRel, null, diagnostics);
    }

    private static bool IsFileDirty(WorldProject project, WorldFileKind kind, string normalizedRel)
    {
        foreach (WorldFileTarget dirty in project.DirtyFiles)
        {
            if (dirty.Kind != kind)
            {
                continue;
            }

            if (kind == WorldFileKind.WorldInfo
                || string.Equals(WorldProject.NormalizeRelativePath(dirty.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryIdentifyWorldFile(
        WorldProject project,
        string normalizedRel,
        out WorldFileKind kind,
        out string? existingDictKey)
    {
        existingDictKey = null;

        if (string.Equals(normalizedRel, WorldProject.NormalizeRelativePath(project.Placement.RelativePath), StringComparison.OrdinalIgnoreCase))
        {
            kind = WorldFileKind.WorldCsx;
            return true;
        }

        if (string.Equals(normalizedRel, WorldProject.NormalizeRelativePath(project.Init.RelativePath), StringComparison.OrdinalIgnoreCase))
        {
            kind = WorldFileKind.InitCsx;
            return true;
        }

        if (string.Equals(normalizedRel, TemplatesLoadRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            kind = WorldFileKind.TemplatesLoadCsx;
            return true;
        }

        string manifestRel = WorldProject.NormalizeRelativePath(Path.ChangeExtension(project.Placement.RelativePath, ".manifest.xml"));
        if (string.Equals(normalizedRel, manifestRel, StringComparison.OrdinalIgnoreCase))
        {
            kind = WorldFileKind.Manifest;
            return true;
        }

        if (string.Equals(normalizedRel, "__Editor.json", StringComparison.OrdinalIgnoreCase))
        {
            kind = WorldFileKind.EditorJson;
            return true;
        }

        foreach (KeyValuePair<string, ModelListDocument> kv in project.ModelLists)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.ModelsTxt;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, SoundListDocument> kv in project.SoundLists)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.SoundsTxt;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, CrossSectionListDocument> kv in project.CrossSectionLists)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.CrossSectionsTxt;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, EnvironmentProfileDocument> kv in project.Environments)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.EnvironmentXml;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, LaneLayoutDocument> kv in project.LaneLayouts)
        {
            if (kv.Value.IsOppositionDerived || string.IsNullOrEmpty(kv.Value.RelativePath))
            {
                continue;
            }

            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.LaneLayoutXml;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, CrossSectionDocument> kv in project.CrossSections)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.CrossSectionXml;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, SplineTemplateDocument> kv in project.SplineTemplates)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.SplineTemplateCsx;
                existingDictKey = kv.Key;
                return true;
            }
        }

        foreach (KeyValuePair<string, JunctionTemplateDocument> kv in project.JunctionTemplates)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(kv.Value.RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                kind = WorldFileKind.JunctionTemplateCsx;
                existingDictKey = kv.Key;
                return true;
            }
        }

        kind = default;
        return false;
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

    private static void SyncCrossSectionsFromListsOnReload(WorldProject project, List<ParseDiagnostic> diagnostics)
    {
        HashSet<string> activeKeys = new(StringComparer.Ordinal);
        foreach (CrossSectionListDocument listDoc in project.CrossSectionLists.Values)
        {
            foreach (CrossSectionListEntry entry in listDoc.Entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Key))
                {
                    activeKeys.Add(entry.Key);
                }
            }
        }

        List<string> staleKeys = new();
        foreach (KeyValuePair<string, CrossSectionDocument> kv in project.CrossSections)
        {
            if (!activeKeys.Contains(kv.Key) && !IsFileDirty(project, WorldFileKind.CrossSectionXml, kv.Value.RelativePath))
            {
                staleKeys.Add(kv.Key);
            }
        }

        foreach (string staleKey in staleKeys)
        {
            project.CrossSections.Remove(staleKey);
        }

        foreach (CrossSectionListDocument listDoc in project.CrossSectionLists.Values)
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
                if (IsFileDirty(project, WorldFileKind.CrossSectionXml, xmlWorldRel))
                {
                    continue;
                }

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
            if (IsSplineTemplateScript(tplWorldRel, tplText))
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
            else if (IsJunctionTemplateScript(tplWorldRel, tplText))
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

    private static bool IsInitScript(string normalizedLoad, string content)
    {
        if (string.Equals(Path.GetFileName(normalizedLoad), "Init.csx", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return content.Contains(CsxApiSymbols.ModelsLoadListCall, StringComparison.Ordinal)
            || content.Contains(CsxApiSymbols.CrossSectionsLoadListCall, StringComparison.Ordinal)
            || content.Contains(CsxApiSymbols.NetworkLaneLayoutsLoadCall, StringComparison.Ordinal)
            || content.Contains($"{CsxApiSymbols.NetworkLaneTrafficPath}.", StringComparison.Ordinal);
    }

    private static bool IsSplineTemplateScript(string normalizedLoad, string content)
    {
        if (normalizedLoad.StartsWith("Templates/Splines/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return content.Contains(CsxApiSymbols.NetworkTemplatesCreateSplineCall, StringComparison.Ordinal)
            && !content.Contains(CsxApiSymbols.NetworkTemplatesCreateJunctionCall, StringComparison.Ordinal);
    }

    private static bool IsJunctionTemplateScript(string normalizedLoad, string content)
    {
        if (normalizedLoad.StartsWith("Templates/Junctions/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return content.Contains(CsxApiSymbols.NetworkTemplatesCreateJunctionCall, StringComparison.Ordinal)
            && !content.Contains(CsxApiSymbols.NetworkTemplatesCreateSplineCall, StringComparison.Ordinal);
    }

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

        foreach (SyntaxNode node in root.DescendantNodes())
        {
            if (node is VariableDeclaratorSyntax declarator
                && declarator.Initializer is not null
                && evaluator.TryEvalString(declarator.Initializer.Value, out string strVal))
            {
                evaluator.SetString(declarator.Identifier.ValueText, strVal, preferExistingScope: false);
                continue;
            }

            if (node is not InvocationExpressionSyntax invocation
                || invocation.Expression is not MemberAccessExpressionSyntax ma
                || !TryBuildMemberAccessPath(ma.Expression, out string receiverPath))
            {
                continue;
            }

            string methodName = ma.Name.Identifier.ValueText;
            SeparatedSyntaxList<ArgumentSyntax> args = invocation.ArgumentList.Arguments;

            if ((receiverPath == CsxApiSymbols.Models || receiverPath == CsxApiSymbols.Sounds)
                && methodName == CsxApiSymbols.LoadList)
            {
                string? bundleKey = null;
                string? relPath = null;
                if (args.Count == 1 && evaluator.TryEvalString(args[0].Expression, out string p1))
                {
                    relPath = ResolveScriptRelativeToWorldRoot(p1, scriptDir, rootWorldDir);
                }
                else if (args.Count == 2
                    && evaluator.TryEvalString(args[0].Expression, out string k)
                    && evaluator.TryEvalString(args[1].Expression, out string p2))
                {
                    bundleKey = k;
                    relPath = ResolveScriptRelativeToWorldRoot(p2, scriptDir, rootWorldDir);
                }

                if (relPath is not null)
                {
                    if (receiverPath == CsxApiSymbols.Models)
                    {
                        targetInit.ModelLists.Add(new AssetListLoadReference(bundleKey, relPath));
                    }
                    else
                    {
                        targetInit.SoundLists.Add(new AssetListLoadReference(bundleKey, relPath));
                    }
                }
            }
            else if (receiverPath == CsxApiSymbols.CrossSections && methodName == CsxApiSymbols.LoadList && args.Count == 1
                && evaluator.TryEvalString(args[0].Expression, out string csListPath))
            {
                targetInit.CrossSectionLists.Add(ResolveScriptRelativeToWorldRoot(csListPath, scriptDir, rootWorldDir));
            }
            else if (receiverPath == CsxApiSymbols.CrossSections && methodName == CsxApiSymbols.Load && args.Count == 2
                && evaluator.TryEvalString(args[0].Expression, out string csKey)
                && evaluator.TryEvalString(args[1].Expression, out string csPath))
            {
                legacyCrossSections.Add(new CrossSectionListEntry(csKey, ResolveScriptRelativeToWorldRoot(csPath, scriptDir, rootWorldDir)));
            }
            else if (receiverPath == CsxApiSymbols.NetworkLaneLayoutsPath && methodName == CsxApiSymbols.Load && args.Count == 2
                && evaluator.TryEvalString(args[0].Expression, out string llKey)
                && evaluator.TryEvalString(args[1].Expression, out string llPath))
            {
                targetInit.LaneLayouts.Add(new ResourceLoadReference(llKey, ResolveScriptRelativeToWorldRoot(llPath, scriptDir, rootWorldDir)));
            }
            else if (receiverPath == CsxApiSymbols.NetworkLaneLayoutsPath && methodName == CsxApiSymbols.AddOpposition && args.Count == 2
                && evaluator.TryEvalString(args[0].Expression, out string oppKey)
                && evaluator.TryEvalString(args[1].Expression, out string baseKey))
            {
                targetInit.LaneLayoutOppositions.Add(new LaneLayoutOppositionReference(oppKey, baseKey));
            }
            else if (receiverPath == CsxApiSymbols.NetworkLaneTrafficPath && methodName == CsxApiSymbols.AddType && args.Count == 3
                && evaluator.TryEvalString(args[0].Expression, out string tKey)
                && evaluator.TryEvalString(args[1].Expression, out string tName)
                && evaluator.TryEvalString(args[2].Expression, out string tColor))
            {
                targetInit.LaneTraffic.Types.Add(new LaneTrafficTypeDefinition(tKey, tName, tColor));
            }
            else if (receiverPath == CsxApiSymbols.NetworkLaneTrafficPath && methodName == CsxApiSymbols.AddGroup && args.Count == 3
                && evaluator.TryEvalString(args[0].Expression, out string gKey)
                && evaluator.TryEvalString(args[1].Expression, out string gTypes)
                && evaluator.TryEvalString(args[2].Expression, out string gColor))
            {
                List<string> typeKeys = gTypes
                    .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();
                targetInit.LaneTraffic.Groups.Add(new LaneTrafficGroupDefinition(gKey, typeKeys, gColor));
            }
        }
    }

    private static bool TryBuildMemberAccessPath(ExpressionSyntax expression, out string path)
    {
        if (expression is IdentifierNameSyntax ident)
        {
            path = ident.Identifier.ValueText;
            return true;
        }

        if (expression is MemberAccessExpressionSyntax ma
            && TryBuildMemberAccessPath(ma.Expression, out string prefix))
        {
            path = $"{prefix}.{ma.Name.Identifier.ValueText}";
            return true;
        }

        path = string.Empty;
        return false;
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
