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
}
