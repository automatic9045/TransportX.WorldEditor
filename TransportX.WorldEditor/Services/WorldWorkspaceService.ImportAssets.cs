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
    public bool ImportExistingModelList(string sourceFilePath, out string? registeredRelativePath)
    {
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        string normalizedInit = project is null ? string.Empty : WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project is null || project.IsProtected(normalizedInit))
        {
            if (project is not null)
            {
                LastStatusMessage.Value = "Init.csx が上書き保護されているため、既存モデルリストを読み込めません。";
            }

            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                string.Empty,
                rel => project.ModelLists.ContainsKey(rel),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string text = File.ReadAllText(fullPath, Encoding.UTF8);
        (ModelListDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = ModelListSerializer.Parse(null, normalizedRel, fullPath, text);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"モデルリスト '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        AssetListLoadReference initRef = new(null, normalizedRel);
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.ModelsTxt, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"既存モデルリスト '{normalizedRel}' を追加",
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

        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingSoundList(string sourceFilePath, out string? registeredRelativePath)
    {
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        string normalizedInit = project is null ? string.Empty : WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project is null || project.IsProtected(normalizedInit))
        {
            if (project is not null)
            {
                LastStatusMessage.Value = "Init.csx が上書き保護されているため、既存サウンドリストを読み込めません。";
            }

            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                string.Empty,
                rel => project.SoundLists.ContainsKey(rel),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string text = File.ReadAllText(fullPath, Encoding.UTF8);
        (SoundListDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = SoundListSerializer.Parse(null, normalizedRel, fullPath, text);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"サウンドリスト '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        AssetListLoadReference initRef = new(null, normalizedRel);
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.SoundsTxt, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"既存サウンドリスト '{normalizedRel}' を追加",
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

        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingCrossSectionList(string sourceFilePath, out string? registeredRelativePath)
    {
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        string normalizedInit = project is null ? string.Empty : WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project is null || project.IsProtected(normalizedInit))
        {
            if (project is not null)
            {
                LastStatusMessage.Value = "Init.csx が上書き保護されているため、既存断面リストを読み込めません。";
            }

            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                string.Empty,
                rel => project.CrossSectionLists.ContainsKey(rel),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string text = File.ReadAllText(fullPath, Encoding.UTF8);
        (CrossSectionListDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = CrossSectionListSerializer.Parse(normalizedRel, fullPath, text);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"断面リスト '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        string listDir = WorldProjectStorage.GetListDirectory(project.WorldDirectory, normalizedRel);
        Dictionary<string, CrossSectionDocument> loadedSections = new(StringComparer.Ordinal);
        foreach (CrossSectionListEntry entry in doc.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key)
                || string.IsNullOrWhiteSpace(entry.RelativePath)
                || project.CrossSections.ContainsKey(entry.Key)
                || loadedSections.ContainsKey(entry.Key))
            {
                continue;
            }

            string xmlFullPath = Path.GetFullPath(Path.Combine(listDir, entry.RelativePath));
            if (!File.Exists(xmlFullPath))
            {
                continue;
            }

            string xmlWorldRel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, xmlFullPath));
            string xmlText = File.ReadAllText(xmlFullPath, Encoding.UTF8);
            (CrossSectionDocument? csDoc, IReadOnlyList<ParseDiagnostic> csDiag) = CrossSectionXmlSerializer.Parse(entry.Key, xmlWorldRel, xmlFullPath, xmlText);
            if (csDoc is not null)
            {
                loadedSections[entry.Key] = csDoc;
            }
        }

        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.CrossSectionsTxt, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"既存断面リスト '{normalizedRel}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.CrossSectionLists[normalizedRel] = doc;
                project.Init.CrossSectionLists.Add(normalizedRel);
                foreach (KeyValuePair<string, CrossSectionDocument> kv in loadedSections)
                {
                    project.CrossSections[kv.Key] = kv.Value;
                }
            },
            () =>
            {
                project.CrossSectionLists.Remove(normalizedRel);
                project.Init.CrossSectionLists.Remove(normalizedRel);
                foreach (string key in loadedSections.Keys)
                {
                    project.CrossSections.Remove(key);
                }
            }));

        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingLaneLayout(string sourceFilePath, string? desiredKey, out string? registeredKey, out string? registeredRelativePath)
    {
        registeredKey = null;
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        string normalizedInit = project is null ? string.Empty : WorldProject.NormalizeRelativePath(project.Init.RelativePath);
        if (project is null || project.IsProtected(normalizedInit))
        {
            if (project is not null)
            {
                LastStatusMessage.Value = "Init.csx が上書き保護されているため、既存 LaneLayout を読み込めません。";
            }

            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                "LaneLayouts",
                rel => project.LaneLayouts.Values.Any(l => string.Equals(WorldProject.NormalizeRelativePath(l.RelativePath), rel, StringComparison.OrdinalIgnoreCase)),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string key = ResolveUniqueResourceKey(
            desiredKey,
            Path.GetFileNameWithoutExtension(fullPath),
            k => project.LaneLayouts.ContainsKey(k));

        string xml = File.ReadAllText(fullPath, Encoding.UTF8);
        (LaneLayoutDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = LaneLayoutXmlSerializer.Parse(key, normalizedRel, fullPath, xml);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"LaneLayout '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        ResourceLoadReference initRef = new(key, normalizedRel);
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.LaneLayoutXml, normalizedRel),
            new(WorldFileKind.InitCsx, normalizedInit),
        };

        Execute(new DelegateEditorCommand(
            $"既存 LaneLayout '{key}' を追加",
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

        registeredKey = key;
        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingSplineTemplate(string sourceFilePath, string? desiredKey, out string? registeredKey, out string? registeredRelativePath)
    {
        registeredKey = null;
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        if (project.IsProtected(WorldProjectStorage.TemplatesLoadRelativePath))
        {
            LastStatusMessage.Value = "Templates/Load.csx が上書き保護されているため、既存 SplineTemplate を読み込めません。";
            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                "Templates/Splines",
                rel => project.SplineTemplates.Values.Any(t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), rel, StringComparison.OrdinalIgnoreCase)),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string scriptText = File.ReadAllText(fullPath, Encoding.UTF8);
        (SplineTemplateDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = SplineTemplateCsxSerializer.Parse(fullPath, scriptText, normalizedRel);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"SplineTemplate '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        string fallbackBase = !string.IsNullOrWhiteSpace(doc.Key) ? doc.Key : Path.GetFileNameWithoutExtension(fullPath);
        string uniqueKey = ResolveUniqueResourceKey(
            desiredKey,
            fallbackBase,
            k => project.SplineTemplates.ContainsKey(k));
        doc.Key = uniqueKey;

        string previousDefaultTemplate = PlacementSplineTemplateKey.Value;
        List<WorldFileTarget> targets =
        [
            new(WorldFileKind.SplineTemplateCsx, normalizedRel),
            new(WorldFileKind.TemplatesLoadCsx, WorldProjectStorage.TemplatesLoadRelativePath),
        ];

        Execute(new DelegateEditorCommand(
            $"既存 SplineTemplate '{uniqueKey}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.SplineTemplates[uniqueKey] = doc;
                if (string.IsNullOrEmpty(PlacementSplineTemplateKey.Value))
                {
                    PlacementSplineTemplateKey.Value = uniqueKey;
                }
            },
            () =>
            {
                project.SplineTemplates.Remove(uniqueKey);
                PlacementSplineTemplateKey.Value = previousDefaultTemplate;
            }));

        registeredKey = uniqueKey;
        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingJunctionTemplate(string sourceFilePath, string? desiredKey, out string? registeredKey, out string? registeredRelativePath)
    {
        registeredKey = null;
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        if (project.IsProtected(WorldProjectStorage.TemplatesLoadRelativePath))
        {
            LastStatusMessage.Value = "Templates/Load.csx が上書き保護されているため、既存 JunctionTemplate を読み込めません。";
            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                "Templates/Junctions",
                rel => project.JunctionTemplates.Values.Any(t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), rel, StringComparison.OrdinalIgnoreCase)),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string scriptText = File.ReadAllText(fullPath, Encoding.UTF8);
        (JunctionTemplateDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = JunctionTemplateCsxSerializer.Parse(fullPath, scriptText, normalizedRel);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"JunctionTemplate '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        string fallbackBase = !string.IsNullOrWhiteSpace(doc.Key) ? doc.Key : Path.GetFileNameWithoutExtension(fullPath);
        string uniqueKey = ResolveUniqueResourceKey(
            desiredKey,
            fallbackBase,
            k => project.JunctionTemplates.ContainsKey(k));
        doc.Key = uniqueKey;

        string previousDefaultTemplate = PlacementJunctionTemplateKey.Value;
        List<WorldFileTarget> targets =
        [
            new(WorldFileKind.JunctionTemplateCsx, normalizedRel),
            new(WorldFileKind.TemplatesLoadCsx, WorldProjectStorage.TemplatesLoadRelativePath),
        ];

        Execute(new DelegateEditorCommand(
            $"既存 JunctionTemplate '{uniqueKey}' を追加",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.JunctionTemplates[uniqueKey] = doc;
                if (string.IsNullOrEmpty(PlacementJunctionTemplateKey.Value))
                {
                    PlacementJunctionTemplateKey.Value = uniqueKey;
                }
            },
            () =>
            {
                project.JunctionTemplates.Remove(uniqueKey);
                PlacementJunctionTemplateKey.Value = previousDefaultTemplate;
            }));

        registeredKey = uniqueKey;
        registeredRelativePath = normalizedRel;
        return true;
    }

    public bool ImportExistingEnvironment(string sourceFilePath, out string? registeredRelativePath)
    {
        registeredRelativePath = null;
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、既存環境設定を読み込めません。";
            return false;
        }

        if (!TryResolveImportTarget(
                project,
                sourceFilePath,
                string.Empty,
                rel => project.Environments.ContainsKey(rel),
                out string fullPath,
                out string normalizedRel))
        {
            return false;
        }

        string xml = File.ReadAllText(fullPath, Encoding.UTF8);
        (EnvironmentProfileDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = EnvironmentProfileXmlSerializer.Parse(normalizedRel, fullPath, xml);
        if (doc is null)
        {
            ParseDiagnostics.Value = diag;
            LastStatusMessage.Value = $"環境設定 '{Path.GetFileName(fullPath)}' の解析に失敗しました。";
            return false;
        }

        string? previousEnvPath = project.Placement.EnvironmentPath;
        IReadOnlyList<WorldFileTarget> targets = new WorldFileTarget[]
        {
            new(WorldFileKind.EnvironmentXml, normalizedRel),
            new(WorldFileKind.WorldCsx, normalizedWorld),
        };

        Execute(new DelegateEditorCommand(
            $"既存環境設定 '{normalizedRel}' を読込",
            InvalidationScope.FullRebuild,
            targets,
            () =>
            {
                project.Environments[normalizedRel] = doc;
                project.Placement.EnvironmentPath = normalizedRel;
            },
            () =>
            {
                project.Environments.Remove(normalizedRel);
                project.Placement.EnvironmentPath = previousEnvPath;
            }));

        registeredRelativePath = normalizedRel;
        return true;
    }

    private bool TryResolveImportTarget(
        WorldProject project,
        string sourceFilePath,
        string preferredSubfolder,
        Func<string, bool> isAlreadyLoaded,
        out string destinationFullPath,
        out string normalizedRelativePath)
    {
        destinationFullPath = string.Empty;
        normalizedRelativePath = string.Empty;

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            LastStatusMessage.Value = "選択されたファイルが見つかりません。";
            return false;
        }

        string fullSource = Path.GetFullPath(sourceFilePath);
        string worldDirFull = Path.GetFullPath(project.WorldDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (fullSource.StartsWith(worldDirFull, StringComparison.OrdinalIgnoreCase))
        {
            string rel = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, fullSource));
            if (isAlreadyLoaded(rel))
            {
                LastStatusMessage.Value = $"ファイル '{rel}' は既にプロジェクトへ登録されています。";
                return false;
            }

            destinationFullPath = fullSource;
            normalizedRelativePath = rel;
            return true;
        }

        string destDir = string.IsNullOrEmpty(preferredSubfolder)
            ? project.WorldDirectory
            : Path.Combine(project.WorldDirectory, preferredSubfolder);
        Directory.CreateDirectory(destDir);

        string baseName = Path.GetFileNameWithoutExtension(fullSource);
        string ext = Path.GetExtension(fullSource);
        string candidatePath = Path.Combine(destDir, $"{baseName}{ext}");
        int suffix = 2;
        while (File.Exists(candidatePath))
        {
            candidatePath = Path.Combine(destDir, $"{baseName}_{suffix}{ext}");
            suffix++;
        }

        File.Copy(fullSource, candidatePath, overwrite: false);
        destinationFullPath = Path.GetFullPath(candidatePath);
        normalizedRelativePath = WorldProject.NormalizeRelativePath(Path.GetRelativePath(project.WorldDirectory, destinationFullPath));
        return true;
    }

    private static string ResolveUniqueResourceKey(string? desiredKey, string fallbackBase, Func<string, bool> exists)
    {
        string raw = string.IsNullOrWhiteSpace(desiredKey) ? fallbackBase : desiredKey.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = "Resource";
        }

        string candidate = raw;
        int n = 2;
        while (exists(candidate))
        {
            candidate = $"{raw}_{n}";
            n++;
        }

        return candidate;
    }
}
