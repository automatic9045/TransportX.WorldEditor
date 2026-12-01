using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Verification;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Serialization.Lists;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Serialization.Xml;

namespace TransportX.WorldEditor.Services;

public sealed partial class WorldWorkspaceService
{
    public bool AddNewLaneLayout(string key, string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key) || project.LaneLayouts.ContainsKey(key))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        LaneLayoutDocument doc = CreateDefaultSymmetricLayout(key, normalizedRel);
        ResourceLoadReference initRef = new ResourceLoadReference(key, normalizedRel);

        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new WorldFileTarget(WorldFileKind.LaneLayoutXml, normalizedRel),
            new WorldFileTarget(WorldFileKind.InitCsx, WorldProject.NormalizeRelativePath(project.Init.RelativePath)),
        };

        Execute(new DelegateEditorCommand(
            $"LaneLayout '{key}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.LaneLayouts[key] = doc;
                project.Init.LaneLayouts.Add(initRef);
            },
            () =>
            {
                project.LaneLayouts.Remove(key);
                project.Init.LaneLayouts.Remove(initRef);
            }));

        return true;
    }

    public CrossSectionDocument CreateDefaultCrossSectionDocument(string key, string worldRelativePath)
    {
        return CreateDefaultRoadCrossSection(key, WorldProject.NormalizeRelativePath(worldRelativePath));
    }

    public bool EnsureCrossSectionDocument(string listRelativePath, string key, string entryRelativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (project.CrossSections.ContainsKey(key))
        {
            return true;
        }

        string listDir = WorldProjectStorage.GetListDirectory(project.WorldDirectory, listRelativePath);
        string xmlFullPath = Path.GetFullPath(Path.Combine(listDir, entryRelativePath));
        string xmlWorldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, xmlFullPath));
        if (File.Exists(xmlFullPath))
        {
            string xml = File.ReadAllText(xmlFullPath, Encoding.UTF8);
            (CrossSectionDocument? loadedDoc, IReadOnlyList<ParseDiagnostic> diag) = CrossSectionXmlSerializer.Parse(key, xmlWorldRel, xmlFullPath, xml);
            if (loadedDoc is null)
            {
                ParseDiagnostics.Value = diag;
                LastStatusMessage.Value = $"CrossSection '{Path.GetFileName(xmlFullPath)}' の解析に失敗しました。";
                return false;
            }

            project.CrossSections[key] = loadedDoc;
            return true;
        }

        CrossSectionDocument newDoc = CreateDefaultRoadCrossSection(key, xmlWorldRel);
        WorldFileTarget target = new(WorldFileKind.CrossSectionXml, xmlWorldRel);
        Execute(new DelegateEditorCommand(
            $"CrossSection '{key}' の XML を新規作成",
            InvalidationScope.FullRebuild,
            target,
            () => project.CrossSections[key] = newDoc,
            () => project.CrossSections.Remove(key)));
        return true;
    }

    public bool TryCopyOrResolveExternalCrossSectionXml(
        string sourceFilePath,
        string listRelativePath,
        string? desiredKey,
        out string entryRelativePath,
        out string worldRelativePath,
        out CrossSectionDocument? parsedDoc,
        out string resolvedKey)
    {
        entryRelativePath = string.Empty;
        worldRelativePath = string.Empty;
        parsedDoc = null;
        resolvedKey = string.Empty;

        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                "CrossSections",
                _ => false,
                out string destFullPath,
                out string normalizedWorldRel))
        {
            return false;
        }

        string key = ResolveUniqueResourceKey(
            desiredKey,
            Path.GetFileNameWithoutExtension(destFullPath),
            k => project.CrossSections.ContainsKey(k));

        string xml = File.ReadAllText(destFullPath, Encoding.UTF8);
        (CrossSectionDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = CrossSectionXmlSerializer.Parse(key, normalizedWorldRel, destFullPath, xml);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"CrossSection '{Path.GetFileName(destFullPath)}' の解析に失敗しました。";
            return false;
        }

        string listDir = WorldProjectStorage.GetListDirectory(project.WorldDirectory, listRelativePath);
        entryRelativePath = Path.GetRelativePath(listDir, destFullPath).Replace('\\', '/');
        worldRelativePath = normalizedWorldRel;
        parsedDoc = doc;
        resolvedKey = key;
        return true;
    }

    public static bool IsCrossSectionKeyReferencedInOtherLists(
        WorldProject project,
        string key,
        string? excludeListRelPath,
        int excludeEntryIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(project);
        string? normExclude = excludeListRelPath is null ? null : WorldProject.NormalizeRelativePath(excludeListRelPath);

        foreach (KeyValuePair<string, CrossSectionListDocument> kv in project.CrossSectionLists)
        {
            bool isExcludedList = normExclude is not null
                && string.Equals(WorldProject.NormalizeRelativePath(kv.Key), normExclude, StringComparison.OrdinalIgnoreCase);

            for (int i = 0; i < kv.Value.Entries.Count; i++)
            {
                if (isExcludedList && i == excludeEntryIndex)
                {
                    continue;
                }

                if (string.Equals(kv.Value.Entries[i].Key, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public bool AddNewCrossSectionList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        string normalizedInit = project is null ? string.Empty : WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project is null || project.IsProtected(normalizedInit))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        if (project.CrossSectionLists.ContainsKey(normalizedRel))
        {
            return false;
        }

        CrossSectionListDocument doc = new() { RelativePath = normalizedRel };
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.CrossSectionsTxt, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"断面リスト '{normalizedRel}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.CrossSectionLists[normalizedRel] = doc;
                project.Init.CrossSectionLists.Add(normalizedRel);
            },
            () =>
            {
                project.CrossSectionLists.Remove(normalizedRel);
                project.Init.CrossSectionLists.Remove(normalizedRel);
            }));

        return true;
    }

    public bool AddNewModelList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || project.IsProtected(project.Init.RelativePath))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        if (project.ModelLists.ContainsKey(normalizedRel))
        {
            return false;
        }

        ModelListDocument doc = new ModelListDocument { RelativePath = normalizedRel };
        AssetListLoadReference initRef = new AssetListLoadReference(null, normalizedRel);
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new WorldFileTarget(WorldFileKind.ModelsTxt, normalizedRel),
            new WorldFileTarget(WorldFileKind.InitCsx, WorldProject.NormalizeRelativePath(project.Init.RelativePath)),
        };

        Execute(new DelegateEditorCommand(
            $"モデルリスト '{normalizedRel}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.ModelLists[normalizedRel] = doc;
                project.Init.ModelLists.Add(initRef);
            },
            () =>
            {
                project.ModelLists.Remove(normalizedRel);
                project.Init.ModelLists.Remove(initRef);
            }));

        return true;
    }

    public bool AddNewSoundList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || project.IsProtected(project.Init.RelativePath))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        if (project.SoundLists.ContainsKey(normalizedRel))
        {
            return false;
        }

        SoundListDocument doc = new SoundListDocument { RelativePath = normalizedRel };
        AssetListLoadReference initRef = new AssetListLoadReference(null, normalizedRel);
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new WorldFileTarget(WorldFileKind.SoundsTxt, normalizedRel),
            new WorldFileTarget(WorldFileKind.InitCsx, WorldProject.NormalizeRelativePath(project.Init.RelativePath)),
        };

        Execute(new DelegateEditorCommand(
            $"サウンドリスト '{normalizedRel}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.SoundLists[normalizedRel] = doc;
                project.Init.SoundLists.Add(initRef);
            },
            () =>
            {
                project.SoundLists.Remove(normalizedRel);
                project.Init.SoundLists.Remove(initRef);
            }));

        return true;
    }

    public bool RemoveModelList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        return project is not null
            && RemoveInitAssetList(project, project.ModelLists, project.Init.ModelLists, relativePath, WorldFileKind.ModelsTxt, "モデルリスト");
    }

    public bool RemoveSoundList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        return project is not null
            && RemoveInitAssetList(project, project.SoundLists, project.Init.SoundLists, relativePath, WorldFileKind.SoundsTxt, "サウンドリスト");
    }

    public bool RemoveCrossSectionList(string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string normalizedInit = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project.IsProtected(normalizedInit))
        {
            LastStatusMessage.Value = "Init.csx が上書き保護されているため、断面リストを削除できません。";
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        if (!project.CrossSectionLists.TryGetValue(normalizedRel, out CrossSectionListDocument? existingDoc))
        {
            return false;
        }

        int refIndex = -1;
        string? existingRef = null;
        for (int i = 0; i < project.Init.CrossSectionLists.Count; i++)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(project.Init.CrossSectionLists[i]), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                refIndex = i;
                existingRef = project.Init.CrossSectionLists[i];
                break;
            }
        }

        Dictionary<string, CrossSectionDocument> orphanedSections = new(StringComparer.Ordinal);
        foreach (CrossSectionListEntry entry in existingDoc.Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.Key)
                && !IsCrossSectionKeyReferencedInOtherLists(project, entry.Key, normalizedRel)
                && project.CrossSections.TryGetValue(entry.Key, out CrossSectionDocument? csDoc))
            {
                orphanedSections[entry.Key] = csDoc;
            }
        }

        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.CrossSectionsTxt, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"断面リスト '{normalizedRel}' を削除",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.CrossSectionLists.Remove(normalizedRel);
                if (existingRef is not null)
                {
                    project.Init.CrossSectionLists.Remove(existingRef);
                }

                foreach (string key in orphanedSections.Keys)
                {
                    project.CrossSections.Remove(key);
                }
            },
            () =>
            {
                project.CrossSectionLists[normalizedRel] = existingDoc;
                if (existingRef is not null)
                {
                    int insertAt = Math.Clamp(refIndex, 0, project.Init.CrossSectionLists.Count);
                    project.Init.CrossSectionLists.Insert(insertAt, existingRef);
                }

                foreach (KeyValuePair<string, CrossSectionDocument> kv in orphanedSections)
                {
                    project.CrossSections[kv.Key] = kv.Value;
                }
            }));

        return true;
    }

    public bool RemoveLaneLayout(string key)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        if (project.LaneLayouts.TryGetValue(key, out LaneLayoutDocument? existing) && existing.IsOppositionDerived)
        {
            int oppIndex = project.Init.LaneLayoutOppositions.FindIndex(
                o => string.Equals(o.Key, key, StringComparison.Ordinal));
            if (oppIndex < 0)
            {
                return false;
            }

            LaneLayoutOppositionReference oppRef = project.Init.LaneLayoutOppositions[oppIndex];
            WorldFileTarget initTarget = new(WorldFileKind.InitCsx, WorldProject.NormalizeRelativePath(project.Init.RelativePath));
            Execute(new DelegateEditorCommand(
                $"反転進路レイアウト '{key}' を削除",
                InvalidationScope.FullRebuild,
                initTarget,
                () =>
                {
                    project.LaneLayouts.Remove(key);
                    project.Init.LaneLayoutOppositions.Remove(oppRef);
                },
                () =>
                {
                    project.LaneLayouts[key] = existing;
                    int insertIdx = Math.Clamp(oppIndex, 0, project.Init.LaneLayoutOppositions.Count);
                    project.Init.LaneLayoutOppositions.Insert(insertIdx, oppRef);
                }));
            return true;
        }

        return RemoveInitResource(project, project.LaneLayouts, project.Init.LaneLayouts, key, WorldFileKind.LaneLayoutXml, "LaneLayout");
    }

    public bool AddNewSplineTemplate(string key, string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        string trimmedKey = key.Trim();
        if (project.SplineTemplates.ContainsKey(trimmedKey))
        {
            return false;
        }

        if (project.IsProtected(WorldProjectStorage.TemplatesLoadRelativePath))
        {
            LastStatusMessage.Value = "Templates/Load.csx が上書き保護されているため、SplineTemplate を追加できません。";
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        string defaultLayout = project.LaneLayouts.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? string.Empty;
        string? defaultCrossSection = project.CrossSections.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        SplineTemplateDocument doc = new()
        {
            Key = trimmedKey,
            RelativePath = normalizedRel,
            OutletLayoutKey = defaultLayout,
        };
        if (!string.IsNullOrEmpty(defaultCrossSection))
        {
            doc.Extrusions.Add(new SplineTemplateExtrusionRule
            {
                Key = "MainSurface",
                CrossSectionKey = defaultCrossSection,
            });
        }

        string previousDefaultTemplate = PlacementSplineTemplateKey.Value;
        List<WorldFileTarget> targets =
        [
            new(WorldFileKind.SplineTemplateCsx, normalizedRel),
            new(WorldFileKind.TemplatesLoadCsx, WorldProjectStorage.TemplatesLoadRelativePath),
        ];

        Execute(new DelegateEditorCommand(
            $"SplineTemplate '{trimmedKey}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.SplineTemplates[trimmedKey] = doc;
                if (string.IsNullOrEmpty(PlacementSplineTemplateKey.Value))
                {
                    PlacementSplineTemplateKey.Value = trimmedKey;
                }
            },
            () =>
            {
                project.SplineTemplates.Remove(trimmedKey);
                PlacementSplineTemplateKey.Value = previousDefaultTemplate;
            }));

        return true;
    }

    public bool CreateNewJunctionTemplate(string desiredKey, out string? registeredKey, out string? registeredRelativePath)
    {
        registeredKey = null;
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string uniqueKey = ResolveUniqueResourceKey(desiredKey, "Junction", k => project.JunctionTemplates.ContainsKey(k));
        string relPath = WorldProjectStorage.BuildJunctionTemplateRelativePath(uniqueKey);
        if (!AddNewJunctionTemplate(uniqueKey, relPath))
        {
            return false;
        }

        registeredKey = uniqueKey;
        registeredRelativePath = relPath;
        return true;
    }

    public bool AddNewJunctionTemplate(string key, string relativePath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        string trimmedKey = key.Trim();
        if (project.JunctionTemplates.ContainsKey(trimmedKey))
        {
            return false;
        }

        if (project.IsProtected(WorldProjectStorage.TemplatesLoadRelativePath))
        {
            LastStatusMessage.Value = "Templates/Load.csx が上書き保護されているため、JunctionTemplate を追加できません。";
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        string defaultLayout = project.LaneLayouts.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? string.Empty;

        JunctionTemplateDocument doc = new()
        {
            Key = trimmedKey,
            RelativePath = normalizedRel,
        };

        if (!string.IsNullOrEmpty(defaultLayout) && project.LaneLayouts.TryGetValue(defaultLayout, out LaneLayoutDocument? layoutDoc))
        {
            doc.Ports.Add(new JunctionPortDefinition("S", defaultLayout, new PoseDegreesModel(0.0, 0.0, 0.0, 0.0, 180.0, 0.0)));
            doc.Ports.Add(new JunctionPortDefinition("N", defaultLayout, new PoseDegreesModel(0.0, 0.0, 24.0, 0.0, 0.0, 0.0)));

            // Add default straight wires between compatible opposite-directed pin pairs
            int laneCount = layoutDoc.Lanes.Count;
            for (int i = 0; i < laneCount; i++)
            {
                int oppositePin = laneCount - 1 - i;
                LaneDefinition fromLane = layoutDoc.Lanes[i];
                LaneDefinition toLane = layoutDoc.Lanes[oppositePin];
                if ((fromLane.Directions == LaneFlowDirections.InOut && toLane.Directions == LaneFlowDirections.InOut)
                    || (fromLane.Directions == LaneFlowDirections.In && toLane.Directions == LaneFlowDirections.Out)
                    || (fromLane.Directions == LaneFlowDirections.Out && toLane.Directions == LaneFlowDirections.In))
                {
                    JunctionPathTemplateModel wire = new()
                    {
                        Key = $"SN_{i}",
                        FromPortKey = "S",
                        FromPinIndex = i,
                        ToPortKey = "N",
                        ToPinIndex = oppositePin,
                    };
                    wire.Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.StraightToEnd, PoseDegreesModel.Identity));
                    doc.Paths.Add(wire);
                }
            }
        }

        string previousDefaultTemplate = PlacementJunctionTemplateKey.Value;
        List<WorldFileTarget> targets =
        [
            new(WorldFileKind.JunctionTemplateCsx, normalizedRel),
            new(WorldFileKind.TemplatesLoadCsx, WorldProjectStorage.TemplatesLoadRelativePath),
        ];

        Execute(new DelegateEditorCommand(
            $"JunctionTemplate '{trimmedKey}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.JunctionTemplates[trimmedKey] = doc;
                if (string.IsNullOrEmpty(PlacementJunctionTemplateKey.Value))
                {
                    PlacementJunctionTemplateKey.Value = trimmedKey;
                }
            },
            () =>
            {
                project.JunctionTemplates.Remove(trimmedKey);
                PlacementJunctionTemplateKey.Value = previousDefaultTemplate;
            }));

        return true;
    }

    public bool MutateJunctionTemplate(
        string key,
        string description,
        Action<JunctionTemplateDocument> mutator,
        string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (!project.JunctionTemplates.TryGetValue(key, out JunctionTemplateDocument? doc))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        if (project.IsProtected(normalizedRel))
        {
            LastStatusMessage.Value = $"テンプレート '{normalizedRel}' は上書き保護されているため編集できません。";
            return false;
        }

        JunctionTemplateDocument before = JunctionAnchorUtilities.DeepCloneJunctionTemplate(doc);
        JunctionTemplateDocument draft = JunctionAnchorUtilities.DeepCloneJunctionTemplate(doc);
        mutator(draft);
        draft.Key = doc.Key;
        draft.RelativePath = doc.RelativePath;

        WorldFileTarget target = new(WorldFileKind.JunctionTemplateCsx, normalizedRel);
        if (!string.IsNullOrEmpty(mergeKey))
        {
            Execute(new MergeableValueCommand<JunctionTemplateDocument>(
                description,
                mergeKey,
                InvalidationScope.FullRebuild,
                target,
                before,
                draft,
                applied =>
                {
                    if (project.JunctionTemplates.TryGetValue(key, out JunctionTemplateDocument? currentDoc))
                    {
                        JunctionAnchorUtilities.CopyJunctionTemplate(applied, currentDoc);
                    }
                }));
        }
        else
        {
            Execute(new DelegateEditorCommand(
                description,
                InvalidationScope.FullRebuild,
                target,
                () =>
                {
                    if (project.JunctionTemplates.TryGetValue(key, out JunctionTemplateDocument? currentDoc))
                    {
                        JunctionAnchorUtilities.CopyJunctionTemplate(draft, currentDoc);
                    }
                },
                () =>
                {
                    if (project.JunctionTemplates.TryGetValue(key, out JunctionTemplateDocument? currentDoc))
                    {
                        JunctionAnchorUtilities.CopyJunctionTemplate(before, currentDoc);
                    }
                }));
        }

        return true;
    }

    public bool MutateSplineTemplate(
        string key,
        string description,
        Action<SplineTemplateDocument> mutator,
        string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (!project.SplineTemplates.TryGetValue(key, out SplineTemplateDocument? doc))
        {
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(doc.RelativePath);
        if (project.IsProtected(normalizedRel))
        {
            LastStatusMessage.Value = $"テンプレート '{normalizedRel}' は上書き保護されているため編集できません。";
            return false;
        }

        SplineTemplateDocument before = SplineAnchorUtilities.DeepCloneSplineTemplate(doc);
        SplineTemplateDocument draft = SplineAnchorUtilities.DeepCloneSplineTemplate(doc);
        mutator(draft);
        draft.Key = doc.Key;
        draft.RelativePath = doc.RelativePath;

        WorldFileTarget target = new(WorldFileKind.SplineTemplateCsx, normalizedRel);
        if (!string.IsNullOrEmpty(mergeKey))
        {
            Execute(new MergeableValueCommand<SplineTemplateDocument>(
                description,
                mergeKey,
                InvalidationScope.FullRebuild,
                target,
                before,
                draft,
                applied =>
                {
                    if (project.SplineTemplates.TryGetValue(key, out SplineTemplateDocument? currentDoc))
                    {
                        SplineAnchorUtilities.CopySplineTemplate(applied, currentDoc);
                    }
                }));
        }
        else
        {
            Execute(new DelegateEditorCommand(
                description,
                InvalidationScope.FullRebuild,
                target,
                () =>
                {
                    if (project.SplineTemplates.TryGetValue(key, out SplineTemplateDocument? currentDoc))
                    {
                        SplineAnchorUtilities.CopySplineTemplate(draft, currentDoc);
                    }
                },
                () =>
                {
                    if (project.SplineTemplates.TryGetValue(key, out SplineTemplateDocument? currentDoc))
                    {
                        SplineAnchorUtilities.CopySplineTemplate(before, currentDoc);
                    }
                }));
        }

        return true;
    }

    public bool RemoveSplineTemplate(string key)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        bool removed = RemoveWorldTemplate(project, project.SplineTemplates, t => t.RelativePath, key, WorldFileKind.SplineTemplateCsx, "SplineTemplate");
        if (removed && string.Equals(PlacementSplineTemplateKey.Value, key, StringComparison.Ordinal))
        {
            PlacementSplineTemplateKey.Value = GetDefaultSplineTemplateKey(project);
        }

        return removed;
    }

    public bool RemoveJunctionTemplate(string key)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        bool removed = RemoveWorldTemplate(project, project.JunctionTemplates, t => t.RelativePath, key, WorldFileKind.JunctionTemplateCsx, "JunctionTemplate");
        if (removed && string.Equals(PlacementJunctionTemplateKey.Value, key, StringComparison.Ordinal))
        {
            PlacementJunctionTemplateKey.Value = GetDefaultJunctionTemplateKey(project);
        }

        return removed;
    }

    private bool RemoveInitAssetList<TDoc>(
        WorldProject project,
        IDictionary<string, TDoc> store,
        IList<AssetListLoadReference> initRefs,
        string relativePath,
        WorldFileKind fileKind,
        string label)
        where TDoc : class
    {
        string normalizedInit = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project.IsProtected(normalizedInit))
        {
            LastStatusMessage.Value = $"Init.csx が上書き保護されているため、{label}を削除できません。";
            return false;
        }

        string normalizedRel = WorldProject.NormalizeRelativePath(relativePath);
        if (!store.TryGetValue(normalizedRel, out TDoc? existingDoc))
        {
            return false;
        }

        int refIndex = -1;
        AssetListLoadReference? existingRef = null;
        for (int i = 0; i < initRefs.Count; i++)
        {
            if (string.Equals(WorldProject.NormalizeRelativePath(initRefs[i].RelativePath), normalizedRel, StringComparison.OrdinalIgnoreCase))
            {
                refIndex = i;
                existingRef = initRefs[i];
                break;
            }
        }

        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new WorldFileTarget(fileKind, normalizedRel),
            new WorldFileTarget(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"{label} '{normalizedRel}' を削除",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                store.Remove(normalizedRel);
                if (existingRef is not null)
                {
                    initRefs.Remove(existingRef);
                }
            },
            () =>
            {
                store[normalizedRel] = existingDoc;
                if (existingRef is not null && !initRefs.Contains(existingRef))
                {
                    int insertAt = Math.Clamp(refIndex, 0, initRefs.Count);
                    initRefs.Insert(insertAt, existingRef);
                }
            }));

        return true;
    }

    private bool RemoveInitResource<TDoc>(
        WorldProject project,
        IDictionary<string, TDoc> store,
        IList<ResourceLoadReference> initRefs,
        string key,
        WorldFileKind fileKind,
        string label)
        where TDoc : class
    {
        string normalizedInit = WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project.IsProtected(normalizedInit))
        {
            LastStatusMessage.Value = $"Init.csx が上書き保護されているため、{label}を削除できません。";
            return false;
        }

        if (!store.TryGetValue(key, out TDoc? existingDoc))
        {
            return false;
        }

        int refIndex = -1;
        ResourceLoadReference? existingRef = null;
        for (int i = 0; i < initRefs.Count; i++)
        {
            if (string.Equals(initRefs[i].Key, key, StringComparison.Ordinal))
            {
                refIndex = i;
                existingRef = initRefs[i];
                break;
            }
        }

        string relPath = existingRef?.RelativePath ?? string.Empty;
        IReadOnlyList<WorldFileTarget> targets = string.IsNullOrEmpty(relPath)
            ? new WorldFileTarget[] { new WorldFileTarget(WorldFileKind.InitCsx, normalizedInit) }
            : new WorldFileTarget[]
            {
                new WorldFileTarget(fileKind, WorldProject.NormalizeRelativePath(relPath)),
                new WorldFileTarget(WorldFileKind.InitCsx, normalizedInit),
            };

        Execute(new DelegateEditorCommand(
            $"{label} '{key}' を削除",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                store.Remove(key);
                if (existingRef is not null)
                {
                    initRefs.Remove(existingRef);
                }
            },
            () =>
            {
                store[key] = existingDoc;
                if (existingRef is not null && !initRefs.Contains(existingRef))
                {
                    int insertAt = Math.Clamp(refIndex, 0, initRefs.Count);
                    initRefs.Insert(insertAt, existingRef);
                }
            }));

        return true;
    }

    private bool RemoveWorldTemplate<TDoc>(
        WorldProject project,
        IDictionary<string, TDoc> store,
        Func<TDoc, string> getRelativePath,
        string key,
        WorldFileKind fileKind,
        string label)
        where TDoc : class
    {
        if (project.IsProtected(WorldProjectStorage.TemplatesLoadRelativePath))
        {
            LastStatusMessage.Value = $"Templates/Load.csx が上書き保護されているため、{label}を削除できません。";
            return false;
        }

        if (!store.TryGetValue(key, out TDoc? existingDoc))
        {
            return false;
        }

        string normalizedTpl = WorldProject.NormalizeRelativePath(getRelativePath(existingDoc));

        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new WorldFileTarget(fileKind, normalizedTpl),
            new WorldFileTarget(WorldFileKind.TemplatesLoadCsx, WorldProjectStorage.TemplatesLoadRelativePath),
        };

        Execute(new DelegateEditorCommand(
            $"{label} '{key}' を削除",
            InvalidationScope.FullRebuild,
            targets,
            () => store.Remove(key),
            () => store[key] = existingDoc));

        return true;
    }
}
