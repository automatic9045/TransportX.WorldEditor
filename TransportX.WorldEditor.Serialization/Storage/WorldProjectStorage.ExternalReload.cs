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
}
