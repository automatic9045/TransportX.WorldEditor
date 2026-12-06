using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Serialization.Storage;

namespace TransportX.WorldEditor.Services;

public enum AssetRenameKind
{
    LaneLayout,
    SplineTemplate,
    JunctionTemplate,
    CrossSection,
    Environment,
    ModelList,
    SoundList,
    CrossSectionList,
}

public readonly record struct AssetRenameNotification(
    AssetRenameKind Kind,
    string OldKey,
    string NewKey,
    string OldRelativePath,
    string NewRelativePath);

public sealed partial class WorldWorkspaceService
{
    public event Action<AssetRenameNotification>? AssetRenamed;

    public bool RenameLaneLayout(string oldKey, string? newKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(oldKey))
        {
            return false;
        }

        string trimmedNew = newKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedNew))
        {
            LastStatusMessage.Value = "進路レイアウトキーが空のため名前を変更できません。";
            return false;
        }

        if (!project.LaneLayouts.TryGetValue(oldKey, out LaneLayoutDocument? existingDoc))
        {
            return false;
        }

        if (string.Equals(oldKey, trimmedNew, StringComparison.Ordinal))
        {
            return true;
        }

        if (project.LaneLayouts.ContainsKey(trimmedNew))
        {
            LastStatusMessage.Value = $"進路レイアウトキー '{trimmedNew}' は既に使用されています。";
            return false;
        }

        string normalizedInit = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project.IsProtected(normalizedInit))
        {
            LastStatusMessage.Value = "Init.csx が上書き保護されているため、進路レイアウトキーを変更できません。";
            return false;
        }

        List<WorldFileTarget> targets = new()
        {
            new WorldFileTarget(WorldFileKind.InitCsx, normalizedInit),
        };

        foreach (SplineTemplateDocument splineTpl in project.SplineTemplates.Values)
        {
            if (string.Equals(splineTpl.OutletLayoutKey, oldKey, StringComparison.Ordinal))
            {
                string tplRel = WorldProjectStorage.GetSplineTemplateRelativePath(splineTpl);
                if (project.IsProtected(tplRel))
                {
                    LastStatusMessage.Value = $"参照中のスプラインテンプレート '{splineTpl.Key}' ({tplRel}) が上書き保護されているため、名前を変更できません。";
                    return false;
                }

                targets.Add(new WorldFileTarget(WorldFileKind.SplineTemplateCsx, tplRel));
            }
        }

        foreach (JunctionTemplateDocument juncTpl in project.JunctionTemplates.Values)
        {
            bool references = juncTpl.Ports.Any(p => string.Equals(p.LayoutKey, oldKey, StringComparison.Ordinal))
                || juncTpl.Relays.Any(r => string.Equals(r.LayoutKey, oldKey, StringComparison.Ordinal));
            if (references)
            {
                string tplRel = WorldProjectStorage.GetJunctionTemplateRelativePath(juncTpl);
                if (project.IsProtected(tplRel))
                {
                    LastStatusMessage.Value = $"参照中のジャンクションテンプレート '{juncTpl.Key}' ({tplRel}) が上書き保護されているため、名前を変更できません。";
                    return false;
                }

                targets.Add(new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, tplRel));
            }
        }

        string relPath = existingDoc.RelativePath;
        Execute(new DelegateEditorCommand(
            $"進路レイアウトキーを '{oldKey}' から '{trimmedNew}' へ変更",
            InvalidationScope.FullRebuild,
            targets,
            () => ApplyLaneLayoutRename(project, oldKey, trimmedNew, relPath),
            () => ApplyLaneLayoutRename(project, trimmedNew, oldKey, relPath)));

        LastStatusMessage.Value = $"進路レイアウトキーを '{trimmedNew}' に変更しました。";
        return true;
    }

    private void ApplyLaneLayoutRename(WorldProject project, string fromKey, string toKey, string relPath)
    {
        if (project.LaneLayouts.TryGetValue(fromKey, out LaneLayoutDocument? doc))
        {
            project.LaneLayouts.Remove(fromKey);
            doc.Key = toKey;
            project.LaneLayouts[toKey] = doc;
        }

        for (int i = 0; i < project.Init.LaneLayouts.Count; i++)
        {
            ResourceLoadReference entry = project.Init.LaneLayouts[i];
            if (string.Equals(entry.Key, fromKey, StringComparison.Ordinal))
            {
                project.Init.LaneLayouts[i] = entry with { Key = toKey };
            }
        }

        for (int i = 0; i < project.Init.LaneLayoutOppositions.Count; i++)
        {
            LaneLayoutOppositionReference opp = project.Init.LaneLayoutOppositions[i];
            string nextKey = string.Equals(opp.Key, fromKey, StringComparison.Ordinal) ? toKey : opp.Key;
            string nextBase = string.Equals(opp.BaseKey, fromKey, StringComparison.Ordinal) ? toKey : opp.BaseKey;
            if (!string.Equals(nextKey, opp.Key, StringComparison.Ordinal)
                || !string.Equals(nextBase, opp.BaseKey, StringComparison.Ordinal))
            {
                project.Init.LaneLayoutOppositions[i] = new LaneLayoutOppositionReference(nextKey, nextBase);
            }
        }

        foreach (LaneLayoutDocument candidate in project.LaneLayouts.Values)
        {
            if (string.Equals(candidate.OppositionBaseKey, fromKey, StringComparison.Ordinal))
            {
                candidate.OppositionBaseKey = toKey;
            }
        }

        foreach (SplineTemplateDocument splineTpl in project.SplineTemplates.Values)
        {
            if (string.Equals(splineTpl.OutletLayoutKey, fromKey, StringComparison.Ordinal))
            {
                splineTpl.OutletLayoutKey = toKey;
            }
        }

        foreach (JunctionTemplateDocument juncTpl in project.JunctionTemplates.Values)
        {
            for (int i = 0; i < juncTpl.Ports.Count; i++)
            {
                JunctionPortDefinition port = juncTpl.Ports[i];
                if (string.Equals(port.LayoutKey, fromKey, StringComparison.Ordinal))
                {
                    juncTpl.Ports[i] = port with { LayoutKey = toKey };
                }
            }

            for (int i = 0; i < juncTpl.Relays.Count; i++)
            {
                JunctionRelayDefinition relay = juncTpl.Relays[i];
                if (string.Equals(relay.LayoutKey, fromKey, StringComparison.Ordinal))
                {
                    juncTpl.Relays[i] = relay with { LayoutKey = toKey };
                }
            }
        }

        AssetRenamed?.Invoke(new AssetRenameNotification(
            AssetRenameKind.LaneLayout,
            fromKey,
            toKey,
            relPath,
            relPath));
    }

    public bool RenameSplineTemplate(string oldKey, string? newKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(oldKey))
        {
            return false;
        }

        string trimmedNew = newKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedNew))
        {
            LastStatusMessage.Value = "テンプレートキーが空のため名前を変更できません。";
            return false;
        }

        if (!project.SplineTemplates.TryGetValue(oldKey, out SplineTemplateDocument? tplDoc))
        {
            return false;
        }

        if (string.Equals(oldKey, trimmedNew, StringComparison.Ordinal))
        {
            return true;
        }

        if (project.SplineTemplates.ContainsKey(trimmedNew))
        {
            LastStatusMessage.Value = $"スプラインテンプレート '{trimmedNew}' は既に存在します。";
            return false;
        }

        string tplRel = WorldProjectStorage.GetSplineTemplateRelativePath(tplDoc);
        if (project.IsProtected(tplRel))
        {
            LastStatusMessage.Value = $"'{tplRel}' は上書き保護されているため、テンプレート名を変更できません。";
            return false;
        }

        bool referencedInWorld = project.Placement.Splines.Any(s => string.Equals(s.TemplateKey, oldKey, StringComparison.Ordinal));
        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (referencedInWorld && project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、配置済みスプラインが参照するテンプレート名を変更できません。";
            return false;
        }

        List<WorldFileTarget> targets = new()
        {
            new WorldFileTarget(WorldFileKind.SplineTemplateCsx, tplRel),
        };
        if (referencedInWorld)
        {
            targets.Add(new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld));
        }

        Execute(new DelegateEditorCommand(
            $"スプラインテンプレート '{oldKey}' を '{trimmedNew}' へ名前変更",
            InvalidationScope.FullRebuild,
            targets,
            () => ApplySplineTemplateRename(project, oldKey, trimmedNew, tplRel),
            () => ApplySplineTemplateRename(project, trimmedNew, oldKey, tplRel)));

        LastStatusMessage.Value = $"スプラインテンプレート名を '{trimmedNew}' に変更しました。";
        return true;
    }

    private void ApplySplineTemplateRename(WorldProject project, string fromKey, string toKey, string relPath)
    {
        if (project.SplineTemplates.TryGetValue(fromKey, out SplineTemplateDocument? tplDoc))
        {
            project.SplineTemplates.Remove(fromKey);
            tplDoc.Key = toKey;
            project.SplineTemplates[toKey] = tplDoc;
        }

        foreach (SplinePlacementNode spline in project.Placement.Splines)
        {
            if (string.Equals(spline.TemplateKey, fromKey, StringComparison.Ordinal))
            {
                spline.TemplateKey = toKey;
            }
        }

        if (string.Equals(PlacementSplineTemplateKey.Value, fromKey, StringComparison.Ordinal))
        {
            PlacementSplineTemplateKey.Value = toKey;
        }

        AssetRenamed?.Invoke(new AssetRenameNotification(
            AssetRenameKind.SplineTemplate,
            fromKey,
            toKey,
            relPath,
            relPath));
    }

    public bool RenameJunctionTemplate(string oldKey, string? newKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(oldKey))
        {
            return false;
        }

        string trimmedNew = newKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedNew))
        {
            LastStatusMessage.Value = "テンプレートキーが空のため名前を変更できません。";
            return false;
        }

        if (!project.JunctionTemplates.TryGetValue(oldKey, out JunctionTemplateDocument? tplDoc))
        {
            return false;
        }

        if (string.Equals(oldKey, trimmedNew, StringComparison.Ordinal))
        {
            return true;
        }

        if (project.JunctionTemplates.ContainsKey(trimmedNew))
        {
            LastStatusMessage.Value = $"ジャンクションテンプレート '{trimmedNew}' は既に存在します。";
            return false;
        }

        string tplRel = WorldProjectStorage.GetJunctionTemplateRelativePath(tplDoc);
        if (project.IsProtected(tplRel))
        {
            LastStatusMessage.Value = $"'{tplRel}' は上書き保護されているため、テンプレート名を変更できません。";
            return false;
        }

        bool referencedInWorld = project.Placement.Junctions.Any(j => string.Equals(j.TemplateKey, oldKey, StringComparison.Ordinal));
        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (referencedInWorld && project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、配置済みジャンクションが参照するテンプレート名を変更できません。";
            return false;
        }

        List<WorldFileTarget> targets = new()
        {
            new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, tplRel),
        };
        if (referencedInWorld)
        {
            targets.Add(new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld));
        }

        Execute(new DelegateEditorCommand(
            $"ジャンクションテンプレート '{oldKey}' を '{trimmedNew}' へ名前変更",
            InvalidationScope.FullRebuild,
            targets,
            () => ApplyJunctionTemplateRename(project, oldKey, trimmedNew, tplRel),
            () => ApplyJunctionTemplateRename(project, trimmedNew, oldKey, tplRel)));

        LastStatusMessage.Value = $"ジャンクションテンプレート名を '{trimmedNew}' に変更しました。";
        return true;
    }

    private void ApplyJunctionTemplateRename(WorldProject project, string fromKey, string toKey, string relPath)
    {
        if (project.JunctionTemplates.TryGetValue(fromKey, out JunctionTemplateDocument? tplDoc))
        {
            project.JunctionTemplates.Remove(fromKey);
            tplDoc.Key = toKey;
            project.JunctionTemplates[toKey] = tplDoc;
        }

        foreach (JunctionPlacementNode junction in project.Placement.Junctions)
        {
            if (string.Equals(junction.TemplateKey, fromKey, StringComparison.Ordinal))
            {
                junction.TemplateKey = toKey;
            }
        }

        if (string.Equals(PlacementJunctionTemplateKey.Value, fromKey, StringComparison.Ordinal))
        {
            PlacementJunctionTemplateKey.Value = toKey;
        }

        AssetRenamed?.Invoke(new AssetRenameNotification(
            AssetRenameKind.JunctionTemplate,
            fromKey,
            toKey,
            relPath,
            relPath));
    }

    public bool RenameCrossSection(string oldKey, string? newKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(oldKey))
        {
            return false;
        }

        string trimmedNew = newKey?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedNew))
        {
            LastStatusMessage.Value = "断面キーが空のため名前を変更できません。";
            return false;
        }

        if (!project.CrossSections.TryGetValue(oldKey, out CrossSectionDocument? csDoc))
        {
            return false;
        }

        if (string.Equals(oldKey, trimmedNew, StringComparison.Ordinal))
        {
            return true;
        }

        if (project.CrossSections.ContainsKey(trimmedNew))
        {
            LastStatusMessage.Value = $"断面キー '{trimmedNew}' は既に使用されています。";
            return false;
        }

        List<WorldFileTarget> targets = new();
        foreach (CrossSectionListDocument list in project.CrossSectionLists.Values)
        {
            if (list.Entries.Any(e => string.Equals(e.Key, oldKey, StringComparison.Ordinal)))
            {
                targets.Add(new WorldFileTarget(WorldFileKind.CrossSectionsTxt, WorldProject.NormalizeRelativePath(list.RelativePath)));
            }
        }

        foreach (SplineTemplateDocument splineTpl in project.SplineTemplates.Values)
        {
            if (splineTpl.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal)))
            {
                string tplRel = WorldProjectStorage.GetSplineTemplateRelativePath(splineTpl);
                if (project.IsProtected(tplRel))
                {
                    LastStatusMessage.Value = $"参照中のスプラインテンプレート '{splineTpl.Key}' ({tplRel}) が上書き保護されているため、断面キーを変更できません。";
                    return false;
                }

                targets.Add(new WorldFileTarget(WorldFileKind.SplineTemplateCsx, tplRel));
            }
        }

        foreach (JunctionTemplateDocument juncTpl in project.JunctionTemplates.Values)
        {
            bool references = juncTpl.Paths.Any(p => p.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal)))
                || juncTpl.Curves.Any(c => c.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal)));
            if (references)
            {
                string tplRel = WorldProjectStorage.GetJunctionTemplateRelativePath(juncTpl);
                if (project.IsProtected(tplRel))
                {
                    LastStatusMessage.Value = $"参照中のジャンクションテンプレート '{juncTpl.Key}' ({tplRel}) が上書き保護されているため、断面キーを変更できません。";
                    return false;
                }

                targets.Add(new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, tplRel));
            }
        }

        bool referencedInWorld = project.Placement.Splines.Any(s => s.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal)))
            || project.Placement.Junctions.Any(j =>
                j.PathOverrides.Any(pov => pov.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal)))
                || j.CurveOverrides.Any(cov => cov.Extrusions.Any(ex => string.Equals(ex.CrossSectionKey, oldKey, StringComparison.Ordinal))));

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (referencedInWorld)
        {
            if (project.IsProtected(normalizedWorld))
            {
                LastStatusMessage.Value = "World.csx が上書き保護されているため、断面キーを変更できません。";
                return false;
            }

            targets.Add(new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld));
        }

        string relPath = csDoc.RelativePath;
        Execute(new DelegateEditorCommand(
            $"断面キーを '{oldKey}' から '{trimmedNew}' へ変更",
            InvalidationScope.FullRebuild,
            targets,
            () => ApplyCrossSectionRename(project, oldKey, trimmedNew, relPath),
            () => ApplyCrossSectionRename(project, trimmedNew, oldKey, relPath)));

        LastStatusMessage.Value = $"断面キーを '{trimmedNew}' に変更しました。";
        return true;
    }

    private void ApplyCrossSectionRename(WorldProject project, string fromKey, string toKey, string relPath)
    {
        if (project.CrossSections.TryGetValue(fromKey, out CrossSectionDocument? csDoc))
        {
            project.CrossSections.Remove(fromKey);
            csDoc.Key = toKey;
            project.CrossSections[toKey] = csDoc;
        }

        foreach (CrossSectionListDocument list in project.CrossSectionLists.Values)
        {
            for (int i = 0; i < list.Entries.Count; i++)
            {
                CrossSectionListEntry entry = list.Entries[i];
                if (string.Equals(entry.Key, fromKey, StringComparison.Ordinal))
                {
                    list.Entries[i] = entry with { Key = toKey };
                }
            }
        }

        foreach (SplineTemplateDocument splineTpl in project.SplineTemplates.Values)
        {
            foreach (SplineTemplateExtrusionRule ex in splineTpl.Extrusions)
            {
                if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                {
                    ex.CrossSectionKey = toKey;
                }
            }
        }

        foreach (SplinePlacementNode spline in project.Placement.Splines)
        {
            foreach (CurveExtrusionPlacementRule ex in spline.Extrusions)
            {
                if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                {
                    ex.CrossSectionKey = toKey;
                }
            }
        }

        foreach (JunctionTemplateDocument juncTpl in project.JunctionTemplates.Values)
        {
            foreach (JunctionPathTemplateModel p in juncTpl.Paths)
            {
                foreach (CurveExtrusionPlacementRule ex in p.Extrusions)
                {
                    if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                    {
                        ex.CrossSectionKey = toKey;
                    }
                }
            }

            foreach (JunctionCurveTemplateModel c in juncTpl.Curves)
            {
                foreach (CurveExtrusionPlacementRule ex in c.Extrusions)
                {
                    if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                    {
                        ex.CrossSectionKey = toKey;
                    }
                }
            }
        }

        foreach (JunctionPlacementNode junction in project.Placement.Junctions)
        {
            foreach (JunctionPathOverrideModel pov in junction.PathOverrides)
            {
                foreach (CurveExtrusionPlacementRule ex in pov.Extrusions)
                {
                    if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                    {
                        ex.CrossSectionKey = toKey;
                    }
                }
            }

            foreach (JunctionCurveOverrideModel cov in junction.CurveOverrides)
            {
                foreach (CurveExtrusionPlacementRule ex in cov.Extrusions)
                {
                    if (string.Equals(ex.CrossSectionKey, fromKey, StringComparison.Ordinal))
                    {
                        ex.CrossSectionKey = toKey;
                    }
                }
            }
        }

        AssetRenamed?.Invoke(new AssetRenameNotification(
            AssetRenameKind.CrossSection,
            fromKey,
            toKey,
            relPath,
            relPath));
    }

    public bool RenameAssetFile(AssetRenameKind kind, string oldRelativePath, string? requestedNewName)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(oldRelativePath))
        {
            return false;
        }

        if (kind is not (AssetRenameKind.Environment or AssetRenameKind.ModelList or AssetRenameKind.SoundList or AssetRenameKind.CrossSectionList))
        {
            return false;
        }

        string oldNorm = WorldProject.NormalizeRelativePath(oldRelativePath);
        string defaultExt = kind == AssetRenameKind.Environment ? ".xml" : ".txt";
        if (!TryBuildRenamedRelativePath(oldNorm, requestedNewName, defaultExt, out string newNorm, out string validationError))
        {
            LastStatusMessage.Value = validationError;
            return false;
        }

        if (string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool existsInStore = kind switch
        {
            AssetRenameKind.Environment => project.Environments.ContainsKey(newNorm),
            AssetRenameKind.ModelList => project.ModelLists.ContainsKey(newNorm),
            AssetRenameKind.SoundList => project.SoundLists.ContainsKey(newNorm),
            AssetRenameKind.CrossSectionList => project.CrossSectionLists.ContainsKey(newNorm),
            _ => false,
        };
        if (existsInStore)
        {
            LastStatusMessage.Value = $"ファイル '{newNorm}' は既に登録されています。";
            return false;
        }

        string oldFullPath = Path.GetFullPath(Path.Combine(project.WorldDirectory, oldNorm.Replace('/', Path.DirectorySeparatorChar)));
        string newFullPath = Path.GetFullPath(Path.Combine(project.WorldDirectory, newNorm.Replace('/', Path.DirectorySeparatorChar)));
        if (!string.Equals(oldFullPath, newFullPath, StringComparison.OrdinalIgnoreCase) && File.Exists(newFullPath))
        {
            LastStatusMessage.Value = $"変更先のファイル '{newNorm}' は既にディスク上に存在します。";
            return false;
        }

        List<WorldFileTarget> targets = new();
        if (kind == AssetRenameKind.Environment)
        {
            if (!project.Environments.ContainsKey(oldNorm))
            {
                return false;
            }

            targets.Add(new WorldFileTarget(WorldFileKind.EnvironmentXml, newNorm));
            bool usedByWorld = !string.IsNullOrEmpty(project.Placement.EnvironmentPath)
                && string.Equals(WorldProject.NormalizeRelativePath(project.Placement.EnvironmentPath), oldNorm, StringComparison.OrdinalIgnoreCase);
            string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
            if (usedByWorld && project.IsProtected(normalizedWorld))
            {
                LastStatusMessage.Value = "World.csx が上書き保護されているため、環境設定ファイル名を変更できません。";
                return false;
            }

            if (usedByWorld)
            {
                targets.Add(new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld));
            }
        }
        else
        {
            string normalizedInit = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
            if (project.IsProtected(normalizedInit))
            {
                LastStatusMessage.Value = "Init.csx が上書き保護されているため、リストファイル名を変更できません。";
                return false;
            }

            bool present = kind switch
            {
                AssetRenameKind.ModelList => project.ModelLists.ContainsKey(oldNorm),
                AssetRenameKind.SoundList => project.SoundLists.ContainsKey(oldNorm),
                AssetRenameKind.CrossSectionList => project.CrossSectionLists.ContainsKey(oldNorm),
                _ => false,
            };
            if (!present)
            {
                return false;
            }

            WorldFileKind fileKind = kind switch
            {
                AssetRenameKind.ModelList => WorldFileKind.ModelsTxt,
                AssetRenameKind.SoundList => WorldFileKind.SoundsTxt,
                _ => WorldFileKind.CrossSectionsTxt,
            };
            targets.Add(new WorldFileTarget(fileKind, newNorm));
            targets.Add(new WorldFileTarget(WorldFileKind.InitCsx, normalizedInit));
        }

        Execute(new DelegateEditorCommand(
            $"ファイル名を '{oldNorm}' から '{newNorm}' へ変更",
            InvalidationScope.FullRebuild,
            targets,
            () => ApplyAssetFileRename(project, kind, oldNorm, newNorm),
            () => ApplyAssetFileRename(project, kind, newNorm, oldNorm)));

        LastStatusMessage.Value = $"ファイル名を '{newNorm}' に変更しました。";
        return true;
    }

    private void ApplyAssetFileRename(WorldProject project, AssetRenameKind kind, string fromRel, string toRel)
    {
        MoveAssetFileOnDisk(project, fromRel, toRel);

        string oldKey = Path.GetFileName(fromRel);
        string newKey = Path.GetFileName(toRel);

        switch (kind)
        {
            case AssetRenameKind.Environment:
            {
                if (project.Environments.TryGetValue(fromRel, out EnvironmentProfileDocument? envDoc))
                {
                    project.Environments.Remove(fromRel);
                    envDoc.RelativePath = toRel;
                    project.Environments[toRel] = envDoc;
                }

                if (!string.IsNullOrEmpty(project.Placement.EnvironmentPath)
                    && string.Equals(WorldProject.NormalizeRelativePath(project.Placement.EnvironmentPath), fromRel, StringComparison.OrdinalIgnoreCase))
                {
                    project.Placement.EnvironmentPath = toRel;
                }

                oldKey = Path.GetFileNameWithoutExtension(fromRel);
                newKey = Path.GetFileNameWithoutExtension(toRel);
                break;
            }

            case AssetRenameKind.ModelList:
            {
                if (project.ModelLists.TryGetValue(fromRel, out ModelListDocument? modelDoc))
                {
                    project.ModelLists.Remove(fromRel);
                    modelDoc.RelativePath = toRel;
                    project.ModelLists[toRel] = modelDoc;
                    oldKey = modelDoc.BundleKey ?? Path.GetFileName(fromRel);
                    newKey = modelDoc.BundleKey ?? Path.GetFileName(toRel);
                }

                for (int i = 0; i < project.Init.ModelLists.Count; i++)
                {
                    AssetListLoadReference item = project.Init.ModelLists[i];
                    if (string.Equals(WorldProject.NormalizeRelativePath(item.RelativePath), fromRel, StringComparison.OrdinalIgnoreCase))
                    {
                        project.Init.ModelLists[i] = item with { RelativePath = toRel };
                    }
                }

                break;
            }

            case AssetRenameKind.SoundList:
            {
                if (project.SoundLists.TryGetValue(fromRel, out SoundListDocument? soundDoc))
                {
                    project.SoundLists.Remove(fromRel);
                    soundDoc.RelativePath = toRel;
                    project.SoundLists[toRel] = soundDoc;
                    oldKey = soundDoc.BundleKey ?? Path.GetFileName(fromRel);
                    newKey = soundDoc.BundleKey ?? Path.GetFileName(toRel);
                }

                for (int i = 0; i < project.Init.SoundLists.Count; i++)
                {
                    AssetListLoadReference item = project.Init.SoundLists[i];
                    if (string.Equals(WorldProject.NormalizeRelativePath(item.RelativePath), fromRel, StringComparison.OrdinalIgnoreCase))
                    {
                        project.Init.SoundLists[i] = item with { RelativePath = toRel };
                    }
                }

                break;
            }

            case AssetRenameKind.CrossSectionList:
            {
                if (project.CrossSectionLists.TryGetValue(fromRel, out CrossSectionListDocument? csListDoc))
                {
                    project.CrossSectionLists.Remove(fromRel);
                    csListDoc.RelativePath = toRel;
                    project.CrossSectionLists[toRel] = csListDoc;
                }

                for (int i = 0; i < project.Init.CrossSectionLists.Count; i++)
                {
                    if (string.Equals(WorldProject.NormalizeRelativePath(project.Init.CrossSectionLists[i]), fromRel, StringComparison.OrdinalIgnoreCase))
                    {
                        project.Init.CrossSectionLists[i] = toRel;
                    }
                }

                break;
            }
        }

        AssetRenamed?.Invoke(new AssetRenameNotification(kind, oldKey, newKey, fromRel, toRel));
    }

    private static void MoveAssetFileOnDisk(WorldProject project, string fromRel, string toRel)
    {
        if (string.IsNullOrWhiteSpace(project.WorldDirectory))
        {
            return;
        }

        string srcFull = Path.GetFullPath(Path.Combine(project.WorldDirectory, fromRel.Replace('/', Path.DirectorySeparatorChar)));
        string dstFull = Path.GetFullPath(Path.Combine(project.WorldDirectory, toRel.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(srcFull) || string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? dstDir = Path.GetDirectoryName(dstFull);
        if (!string.IsNullOrEmpty(dstDir))
        {
            Directory.CreateDirectory(dstDir);
        }

        if (!File.Exists(dstFull))
        {
            File.Move(srcFull, dstFull);
        }
    }

    private static bool TryBuildRenamedRelativePath(
        string oldNormalizedRel,
        string? requestedInput,
        string defaultExtension,
        out string newNormalizedRel,
        out string errorMessage)
    {
        newNormalizedRel = string.Empty;
        errorMessage = string.Empty;

        string trimmed = requestedInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            errorMessage = "新しいファイル名が空です。";
            return false;
        }

        string unified = trimmed.Replace('\\', '/');
        if (Path.IsPathRooted(unified) || unified.Contains("..", StringComparison.Ordinal))
        {
            errorMessage = "絶対パスや '..' を含む名前は指定できません。";
            return false;
        }

        string candidate = unified;
        if (!unified.Contains('/', StringComparison.Ordinal))
        {
            string? oldDir = Path.GetDirectoryName(oldNormalizedRel)?.Replace('\\', '/');
            candidate = string.IsNullOrEmpty(oldDir) ? unified : $"{oldDir}/{unified}";
        }

        if (!Path.HasExtension(candidate))
        {
            candidate += defaultExtension;
        }

        newNormalizedRel = WorldProject.NormalizeRelativePath(candidate);
        string fileName = Path.GetFileName(newNormalizedRel);
        if (string.IsNullOrWhiteSpace(fileName) || 0 <= fileName.IndexOfAny(Path.GetInvalidFileNameChars()))
        {
            errorMessage = $"ファイル名 '{fileName}' に使用できない文字が含まれています。";
            return false;
        }

        return true;
    }
}
