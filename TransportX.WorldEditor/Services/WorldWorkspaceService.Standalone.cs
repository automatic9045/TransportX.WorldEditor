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
    /// <summary>
    /// Opens an editor-compatible standalone spline or junction template <c>.csx</c> file
    /// in standalone editing mode (automatically loading nearby read-only <c>Init.csx</c> context if present).
    /// </summary>
    public bool OpenStandaloneTemplate(
        string filePath,
        out bool isJunction,
        out string? templateKey,
        out string? errorMessage)
    {
        isJunction = false;
        templateKey = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errorMessage = $"テンプレートファイルが見つかりません: {filePath}";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        string fullPath = Path.GetFullPath(filePath);
        string sourceText = File.ReadAllText(fullPath, Encoding.UTF8);
        CsxTemplateKind kind = CsxTemplateClassifier.Classify(sourceText);
        if (kind == CsxTemplateKind.Unknown)
        {
            errorMessage = $"'{Path.GetFileName(fullPath)}' からスプラインまたはジャンクションテンプレートの宣言が見つかりません。";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        if (kind == CsxTemplateKind.Ambiguous)
        {
            errorMessage = $"'{Path.GetFileName(fullPath)}' にはスプラインとジャンクションの両方が含まれているため単体編集できません。";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        isJunction = kind == CsxTemplateKind.JunctionTemplate;
        if (CurrentProject.Value is { IsStandalone: true } existingStandalone
            && TryFindAlreadyOpenStandaloneTemplate(existingStandalone, fullPath, isJunction, out string? existingKey))
        {
            templateKey = existingKey;
            LastStatusMessage.Value = $"テンプレート '{existingKey}' を表示しました。";
            return true;
        }

        IReadOnlyList<string> loadDirectives = CsxTemplateClassifier.ExtractLoadDirectives(fullPath, sourceText);
        string provisionalRel = Path.GetFileName(fullPath);
        SplineTemplateDocument? parsedSpline = null;
        JunctionTemplateDocument? parsedJunction = null;

        if (!isJunction)
        {
            (SplineTemplateDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = SplineTemplateCsxSerializer.Parse(fullPath, sourceText, provisionalRel);
            ParseDiagnostics.Value = diag;
            if (doc is null)
            {
                errorMessage = $"'{Path.GetFileName(fullPath)}' は Editor 互換形式 (<editor-generated>) として解析できませんでした。手書きスクリプトの場合は「インポート」から開いてください。";
                LastStatusMessage.Value = errorMessage;
                return false;
            }

            parsedSpline = doc;
        }
        else
        {
            (JunctionTemplateDocument? doc, IReadOnlyList<ParseDiagnostic> diag) = JunctionTemplateCsxSerializer.Parse(fullPath, sourceText, provisionalRel);
            ParseDiagnostics.Value = diag;
            if (doc is null)
            {
                errorMessage = $"'{Path.GetFileName(fullPath)}' は Editor 互換形式 (<editor-generated>) として解析できませんでした。手書きスクリプトの場合は「インポート」から開いてください。";
                LastStatusMessage.Value = errorMessage;
                return false;
            }

            parsedJunction = doc;
        }

        WorldProject project = EnsureStandaloneProject(fullPath, out bool loadedContext);
        string relKey = BuildStandaloneRelativePath(project, fullPath);

        if (!isJunction && parsedSpline is not null)
        {
            parsedSpline.RelativePath = relKey;
            project.SplineTemplates[parsedSpline.Key] = parsedSpline;
            project.StandaloneFullPaths[relKey] = fullPath;
            project.StandaloneLoadDirectives[relKey] = loadDirectives;
            templateKey = parsedSpline.Key;
        }
        else if (isJunction && parsedJunction is not null)
        {
            parsedJunction.RelativePath = relKey;
            project.JunctionTemplates[parsedJunction.Key] = parsedJunction;
            project.StandaloneFullPaths[relKey] = fullPath;
            project.StandaloneLoadDirectives[relKey] = loadDirectives;
            templateKey = parsedJunction.Key;
        }

        RefreshValidation();
        ProjectRevision.Value++;
        string contextHint = loadedContext ? "（周辺ワールドの参照リソースを読込済）" : string.Empty;
        LastStatusMessage.Value = $"テンプレート '{templateKey}' を開きました{contextHint}。";
        return true;
    }

    /// <summary>
    /// Imports a hand-written (non-<c>&lt;editor-generated&gt;</c>) spline or junction template <c>.csx</c>
    /// into standalone editing mode and marks it dirty so the user can review and save in canonical form.
    /// </summary>
    public bool InspectStandaloneImportCandidates(
        string filePath,
        out IReadOnlyList<StandaloneImportCandidate> candidates,
        out IReadOnlyList<string> loadDirectives,
        out IReadOnlyList<ParseDiagnostic> diagnostics,
        out string? errorMessage)
    {
        candidates = Array.Empty<StandaloneImportCandidate>();
        loadDirectives = Array.Empty<string>();
        diagnostics = Array.Empty<ParseDiagnostic>();
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errorMessage = $"テンプレートファイルが見つかりません: {filePath}";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        string fullPath = Path.GetFullPath(filePath);
        if (!WorldProjectStorage.TryImportStandaloneTemplates(
                fullPath,
                out IReadOnlyList<SplineTemplateDocument> splineDocs,
                out IReadOnlyList<JunctionTemplateDocument> junctionDocs,
                out loadDirectives,
                out diagnostics))
        {
            ParseDiagnostics.Value = diagnostics;
            ParseDiagnostic? firstErr = diagnostics.FirstOrDefault(static d => d.Severity == DiagnosticSeverity.Error);
            errorMessage = firstErr is not null
                ? $"テンプレートのインポートに失敗しました: {firstErr.Message}"
                : $"'{Path.GetFileName(fullPath)}' のインポートに失敗しました。";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        List<StandaloneImportCandidate> list = new(splineDocs.Count + junctionDocs.Count);
        foreach (SplineTemplateDocument st in splineDocs)
        {
            list.Add(new StandaloneImportCandidate(false, st.Key, st, null));
        }

        foreach (JunctionTemplateDocument jt in junctionDocs)
        {
            list.Add(new StandaloneImportCandidate(true, jt.Key, null, jt));
        }

        candidates = list;
        return 0 < list.Count;
    }

    public bool AttachImportedStandaloneTemplates(
        string sourceFilePath,
        IReadOnlyList<StandaloneImportCandidate> selectedCandidates,
        int totalCandidateCount,
        IReadOnlyList<string> loadDirectives,
        IReadOnlyList<ParseDiagnostic> diagnostics,
        out IReadOnlyList<(bool IsJunction, string Key)> importedTemplates)
    {
        importedTemplates = Array.Empty<(bool IsJunction, string Key)>();
        if (selectedCandidates.Count == 0)
        {
            return false;
        }

        string fullPath = Path.GetFullPath(sourceFilePath);
        string sourceDir = Path.GetDirectoryName(fullPath) ?? ".";
        WorldProject project = EnsureStandaloneProject(fullPath, out bool loadedContext);
        ParseDiagnostics.Value = diagnostics;

        List<(bool IsJunction, string Key)> imported = new(selectedCandidates.Count);
        foreach (StandaloneImportCandidate candidate in selectedCandidates)
        {
            string suggestedFullPath = 1 < totalCandidateCount
                ? Path.Combine(sourceDir, $"{SanitizeStandaloneFileName(candidate.Key, candidate.IsJunction ? "Junction" : "Spline")}.csx")
                : fullPath;

            string relKey = BuildUniquePendingStandaloneRelativePath(project, suggestedFullPath, candidate.Key);

            if (!candidate.IsJunction && candidate.SplineDoc is not null)
            {
                candidate.SplineDoc.RelativePath = relKey;
                project.SplineTemplates[candidate.SplineDoc.Key] = candidate.SplineDoc;
                project.StandaloneFullPaths[relKey] = suggestedFullPath;
                project.StandaloneLoadDirectives[relKey] = loadDirectives;
                project.StandalonePendingSaveAs.Add(relKey);
                project.MarkDirty(WorldFileKind.SplineTemplateCsx, relKey);
                imported.Add((false, candidate.SplineDoc.Key));
            }
            else if (candidate.IsJunction && candidate.JunctionDoc is not null)
            {
                candidate.JunctionDoc.RelativePath = relKey;
                project.JunctionTemplates[candidate.JunctionDoc.Key] = candidate.JunctionDoc;
                project.StandaloneFullPaths[relKey] = suggestedFullPath;
                project.StandaloneLoadDirectives[relKey] = loadDirectives;
                project.StandalonePendingSaveAs.Add(relKey);
                project.MarkDirty(WorldFileKind.JunctionTemplateCsx, relKey);
                imported.Add((true, candidate.JunctionDoc.Key));
            }
        }

        if (imported.Count == 0)
        {
            return false;
        }

        importedTemplates = imported;
        RefreshValidation();
        ProjectRevision.Value++;
        string contextHint = loadedContext ? "（周辺ワールドの参照リソースを読込済）" : string.Empty;
        string summaryLabel = imported.Count == 1
            ? $"テンプレート '{imported[0].Key}'"
            : $"{imported.Count} 件のテンプレート";
        LastStatusMessage.Value = $"{summaryLabel} をインポートしました{contextHint}。保存時は「名前を付けて保存」ダイアログが開きます。";
        return true;
    }

    public bool ImportStandaloneTemplate(
        string filePath,
        out bool isJunction,
        out string? templateKey,
        out string? errorMessage)
    {
        isJunction = false;
        templateKey = null;

        if (!InspectStandaloneImportCandidates(
                filePath,
                out IReadOnlyList<StandaloneImportCandidate> candidates,
                out IReadOnlyList<string> loadDirectives,
                out IReadOnlyList<ParseDiagnostic> diag,
                out errorMessage))
        {
            return false;
        }

        if (!AttachImportedStandaloneTemplates(
                filePath,
                [candidates[0]],
                candidates.Count,
                loadDirectives,
                diag,
                out IReadOnlyList<(bool IsJunction, string Key)> imported)
            || imported.Count == 0)
        {
            errorMessage = $"'{Path.GetFileName(filePath)}' からテンプレートを復元できませんでした。";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        isJunction = imported[0].IsJunction;
        templateKey = imported[0].Key;
        return true;
    }

    public IReadOnlyList<WorldFileTarget> GetPendingSaveAsStandaloneTargets(bool dirtyOnly)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone || project.StandalonePendingSaveAs.Count == 0)
        {
            return Array.Empty<WorldFileTarget>();
        }

        List<WorldFileTarget> pending = new();
        if (dirtyOnly)
        {
            foreach (WorldFileTarget dirty in project.DirtyFiles)
            {
                if (dirty.Kind is WorldFileKind.SplineTemplateCsx or WorldFileKind.JunctionTemplateCsx)
                {
                    string norm = WorldProject.NormalizeRelativePath(dirty.RelativePath);
                    if (project.StandalonePendingSaveAs.Contains(norm))
                    {
                        pending.Add(dirty);
                    }
                }
            }
        }
        else
        {
            foreach (SplineTemplateDocument st in project.SplineTemplates.Values)
            {
                string norm = WorldProject.NormalizeRelativePath(st.RelativePath);
                if (project.StandalonePendingSaveAs.Contains(norm))
                {
                    pending.Add(new WorldFileTarget(WorldFileKind.SplineTemplateCsx, norm));
                }
            }

            foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values)
            {
                string norm = WorldProject.NormalizeRelativePath(jt.RelativePath);
                if (project.StandalonePendingSaveAs.Contains(norm))
                {
                    pending.Add(new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, norm));
                }
            }
        }

        return pending;
    }

    public (string InitialDirectory, string SuggestedFileName, string TemplateKey) GetSuggestedStandaloneSaveInfo(WorldFileTarget target)
    {
        WorldProject? project = CurrentProject.Value;
        string norm = WorldProject.NormalizeRelativePath(target.RelativePath);
        string templateKey = Path.GetFileNameWithoutExtension(norm);

        if (project is not null)
        {
            if (target.Kind == WorldFileKind.SplineTemplateCsx)
            {
                SplineTemplateDocument? st = project.SplineTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), norm, StringComparison.OrdinalIgnoreCase));
                if (st is not null)
                {
                    templateKey = st.Key;
                }
            }
            else if (target.Kind == WorldFileKind.JunctionTemplateCsx)
            {
                JunctionTemplateDocument? jt = project.JunctionTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), norm, StringComparison.OrdinalIgnoreCase));
                if (jt is not null)
                {
                    templateKey = jt.Key;
                }
            }

            if (project.StandaloneFullPaths.TryGetValue(norm, out string? suggestedFull) && !string.IsNullOrEmpty(suggestedFull))
            {
                string dir = Path.GetDirectoryName(suggestedFull) ?? project.WorldDirectory;
                string fileName = Path.GetFileName(suggestedFull);
                return (dir, fileName, templateKey);
            }

            return (project.WorldDirectory, $"{SanitizeStandaloneFileName(templateKey, "Template")}.csx", templateKey);
        }

        return (string.Empty, $"{SanitizeStandaloneFileName(templateKey, "Template")}.csx", templateKey);
    }

    public bool AssignStandaloneSavePath(WorldFileTarget target, string chosenFullPath)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone || string.IsNullOrWhiteSpace(chosenFullPath))
        {
            return false;
        }

        string oldNorm = WorldProject.NormalizeRelativePath(target.RelativePath);
        string newFull = Path.GetFullPath(chosenFullPath);
        string newNorm = BuildStandaloneRelativePath(project, newFull);

        if (target.Kind == WorldFileKind.SplineTemplateCsx)
        {
            SplineTemplateDocument? st = project.SplineTemplates.Values.FirstOrDefault(
                t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), oldNorm, StringComparison.OrdinalIgnoreCase));
            if (st is not null)
            {
                st.RelativePath = newNorm;
            }
        }
        else if (target.Kind == WorldFileKind.JunctionTemplateCsx)
        {
            JunctionTemplateDocument? jt = project.JunctionTemplates.Values.FirstOrDefault(
                t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), oldNorm, StringComparison.OrdinalIgnoreCase));
            if (jt is not null)
            {
                jt.RelativePath = newNorm;
            }
        }

        project.StandalonePendingSaveAs.Remove(oldNorm);
        project.StandalonePendingSaveAs.Remove(newNorm);

        if (!string.Equals(oldNorm, newNorm, StringComparison.OrdinalIgnoreCase))
        {
            project.StandaloneFullPaths.Remove(oldNorm);
            if (project.StandaloneLoadDirectives.Remove(oldNorm, out IReadOnlyList<string>? preservedLoads))
            {
                project.StandaloneLoadDirectives[newNorm] = preservedLoads;
            }

            if (project.DirtyFiles.Remove(target))
            {
                project.MarkDirty(target.Kind, newNorm);
            }
        }

        project.StandaloneFullPaths[newNorm] = newFull;
        return true;
    }

    public bool TryGetStandaloneTemplateTarget(bool isJunction, string templateKey, out WorldFileTarget target)
    {
        target = default;
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone || string.IsNullOrEmpty(templateKey))
        {
            return false;
        }

        if (!isJunction && project.SplineTemplates.TryGetValue(templateKey, out SplineTemplateDocument? st))
        {
            target = new WorldFileTarget(WorldFileKind.SplineTemplateCsx, WorldProject.NormalizeRelativePath(st.RelativePath));
            return true;
        }

        if (isJunction && project.JunctionTemplates.TryGetValue(templateKey, out JunctionTemplateDocument? jt))
        {
            target = new WorldFileTarget(WorldFileKind.JunctionTemplateCsx, WorldProject.NormalizeRelativePath(jt.RelativePath));
            return true;
        }

        return false;
    }

    public bool IsStandaloneTemplateDirty(bool isJunction, string templateKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !TryGetStandaloneTemplateTarget(isJunction, templateKey, out WorldFileTarget target))
        {
            return false;
        }

        return project.DirtyFiles.Contains(target);
    }

    public bool IsStandaloneTargetPendingSaveAs(WorldFileTarget target)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone)
        {
            return false;
        }

        return project.StandalonePendingSaveAs.Contains(WorldProject.NormalizeRelativePath(target.RelativePath));
    }

    public WorldProjectSaveResult SaveStandaloneTarget(WorldFileTarget target)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone)
        {
            return new WorldProjectSaveResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<ParseDiagnostic>());
        }

        WorldProjectSaveResult result = WorldProjectStorage.SaveStandaloneTemplate(project, target);
        ProjectRevision.Value++;
        LastStatusMessage.Value = 0 < result.WrittenFiles.Count
            ? $"テンプレート '{Path.GetFileName(result.WrittenFiles[0])}' を保存しました。"
            : 0 < result.SkippedProtectedFiles.Count
                ? "上書き保護または保存先未確定のため保存をスキップしました。"
                : "保存対象のテンプレートがありませんでした。";
        return result;
    }

    public bool RemoveStandaloneTemplate(bool isJunction, string templateKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || !project.IsStandalone || string.IsNullOrEmpty(templateKey))
        {
            return false;
        }

        string? relKey = null;
        WorldFileKind kind;
        if (!isJunction && project.SplineTemplates.Remove(templateKey, out SplineTemplateDocument? st))
        {
            relKey = WorldProject.NormalizeRelativePath(st.RelativePath);
            kind = WorldFileKind.SplineTemplateCsx;
            TemplatePreviewOrbitStates.Remove($"Spline:{templateKey}");
        }
        else if (isJunction && project.JunctionTemplates.Remove(templateKey, out JunctionTemplateDocument? jt))
        {
            relKey = WorldProject.NormalizeRelativePath(jt.RelativePath);
            kind = WorldFileKind.JunctionTemplateCsx;
            TemplatePreviewOrbitStates.Remove($"Junction:{templateKey}");
        }
        else
        {
            return false;
        }

        project.DirtyFiles.Remove(new WorldFileTarget(kind, relKey));
        project.StandalonePendingSaveAs.Remove(relKey);
        project.StandaloneFullPaths.Remove(relKey);
        project.StandaloneLoadDirectives.Remove(relKey);

        RefreshValidation();
        ProjectRevision.Value++;
        return true;
    }

    private static string BuildUniquePendingStandaloneRelativePath(WorldProject project, string suggestedFullPath, string templateKey)
    {
        string baseRel = BuildStandaloneRelativePath(project, suggestedFullPath);
        if (!project.StandaloneFullPaths.ContainsKey(baseRel))
        {
            return baseRel;
        }

        string sanitized = SanitizeStandaloneFileName(templateKey, "Template");
        string candidate = $"{sanitized}.csx";
        int suffix = 2;
        while (project.StandaloneFullPaths.ContainsKey(candidate))
        {
            candidate = $"{sanitized}_{suffix}.csx";
            suffix++;
        }

        return candidate;
    }

    private static string SanitizeStandaloneFileName(string rawName, string fallback)
    {
        return FileNameUtilities.SanitizeFileName(rawName, fallback);
    }

    /// <summary>
    /// Creates a new standalone spline or junction template <c>.csx</c> file at <paramref name="filePath"/>
    /// and opens it in standalone editing mode.
    /// </summary>
    public bool CreateNewStandaloneTemplate(
        string filePath,
        bool isJunction,
        out string? templateKey,
        out string? errorMessage)
    {
        templateKey = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            errorMessage = "保存先ファイルパスが指定されていません。";
            LastStatusMessage.Value = errorMessage;
            return false;
        }

        string fullPath = Path.GetFullPath(filePath);
        WorldProject project = EnsureStandaloneProject(fullPath, out bool loadedContext);
        string rawKey = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            rawKey = isJunction ? "Junction1" : "Spline1";
        }

        string relKey = BuildStandaloneRelativePath(project, fullPath);
        IReadOnlyList<string> loadDirectives = Array.Empty<string>();
        string editorCsxCandidate = Path.Combine(project.WorldDirectory, "__Editor.csx");
        if (File.Exists(editorCsxCandidate))
        {
            string? tplDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(tplDir))
            {
                loadDirectives = [Path.GetRelativePath(tplDir, editorCsxCandidate).Replace('\\', '/')];
            }
        }

        if (!isJunction)
        {
            string defaultLayout = project.LaneLayouts.Keys.FirstOrDefault() ?? "Layout1";
            SplineTemplateDocument doc = new()
            {
                Key = rawKey,
                RelativePath = relKey,
                OutletLayoutKey = defaultLayout,
            };
            project.SplineTemplates[doc.Key] = doc;
            project.StandaloneFullPaths[relKey] = fullPath;
            project.StandaloneLoadDirectives[relKey] = loadDirectives;
            project.MarkDirty(WorldFileKind.SplineTemplateCsx, relKey);
            templateKey = doc.Key;
        }
        else
        {
            string defaultLayout = project.LaneLayouts.Keys.FirstOrDefault() ?? "Layout1";
            JunctionTemplateDocument doc = CreateDefaultStandaloneJunctionTemplate(project, rawKey, relKey, defaultLayout);
            project.JunctionTemplates[doc.Key] = doc;
            project.StandaloneFullPaths[relKey] = fullPath;
            project.StandaloneLoadDirectives[relKey] = loadDirectives;
            project.MarkDirty(WorldFileKind.JunctionTemplateCsx, relKey);
            templateKey = doc.Key;
        }

        WorldProjectStorage.SaveStandaloneTemplates(project, dirtyOnly: true);
        RefreshValidation();
        ProjectRevision.Value++;
        string contextHint = loadedContext ? "（周辺ワールドの参照リソースを読込済）" : string.Empty;
        LastStatusMessage.Value = $"新規テンプレート '{templateKey}' を作成しました{contextHint}。";
        return true;
    }

    private static JunctionTemplateDocument CreateDefaultStandaloneJunctionTemplate(
        WorldProject project,
        string key,
        string relativePath,
        string defaultLayout)
    {
        JunctionTemplateDocument doc = new()
        {
            Key = key,
            RelativePath = relativePath,
        };
        doc.Ports.Add(new JunctionPortDefinition("S", defaultLayout, new PoseDegreesModel(0.0, 0.0, 0.0, 0.0, 180.0, 0.0)));
        doc.Ports.Add(new JunctionPortDefinition("N", defaultLayout, new PoseDegreesModel(0.0, 0.0, 24.0, 0.0, 0.0, 0.0)));

        if (project.LaneLayouts.TryGetValue(defaultLayout, out LaneLayoutDocument? layoutDoc))
        {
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
                    JunctionPathTemplateModel path = new()
                    {
                        Key = $"S{i}_N{oppositePin}",
                        FromPortKey = "S",
                        FromPinIndex = i,
                        ToPortKey = "N",
                        ToPinIndex = oppositePin,
                    };
                    path.Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.StraightToEnd, PoseDegreesModel.Identity, 0.5, null));
                    doc.Paths.Add(path);
                }
            }
        }

        return doc;
    }

    private WorldProject EnsureStandaloneProject(string templateFullPath, out bool loadedContext)
    {
        loadedContext = false;
        WorldProject? existing = CurrentProject.Value;
        if (existing is not null && existing.IsStandalone)
        {
            if (existing.LaneLayouts.Count == 0 && existing.CrossSections.Count == 0 && existing.ModelLists.Count == 0)
            {
                loadedContext = WorldProjectStorage.TryLoadNearbyReadOnlyContext(existing, templateFullPath, out _);
            }
            else
            {
                loadedContext = true;
            }

            return existing;
        }

        string fallbackDir = Path.GetDirectoryName(templateFullPath) ?? ".";
        WorldProject standalone = new()
        {
            IsStandalone = true,
            WorldDirectory = fallbackDir,
            WorldInfoFilePath = templateFullPath,
        };
        loadedContext = WorldProjectStorage.TryLoadNearbyReadOnlyContext(standalone, templateFullPath, out _);

        SuppressDirtyTracking = true;
        try
        {
            if (ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
            {
                StopVerificationRequested?.Invoke();
            }

            FileWatcher.Stop();
            ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
            VerificationErrors.Value = Array.Empty<TransportX.Diagnostics.Error>();
            VerificationSummaryText.Value = "単体テンプレート編集";
            CommandHistory.Clear();
            SelectedPropId.Value = null;
            SelectedSplineId.Value = null;
            SelectedJunctionId.Value = null;
            SelectedBackgroundModelIndex.Value = -1;
            PendingConnectSourcePort.Value = null;
            SavedCameraProject = null;
            SavedCameraPose = null;
            ParseDiagnostics.Value = Array.Empty<ParseDiagnostic>();
            BackgroundScriptDiagnostics.Value = Array.Empty<TransportX.Diagnostics.Error>();
            CurrentProject.Value = standalone;
        }
        finally
        {
            SuppressDirtyTracking = false;
        }

        return standalone;
    }

    private static bool TryFindAlreadyOpenStandaloneTemplate(
        WorldProject project,
        string fullPath,
        bool isJunction,
        out string? templateKey)
    {
        templateKey = null;
        foreach (KeyValuePair<string, string> kv in project.StandaloneFullPaths)
        {
            if (project.StandalonePendingSaveAs.Contains(kv.Key)
                || !string.Equals(kv.Value, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!isJunction)
            {
                SplineTemplateDocument? st = project.SplineTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), kv.Key, StringComparison.OrdinalIgnoreCase));
                if (st is not null)
                {
                    templateKey = st.Key;
                    return true;
                }
            }
            else
            {
                JunctionTemplateDocument? jt = project.JunctionTemplates.Values.FirstOrDefault(
                    t => string.Equals(WorldProject.NormalizeRelativePath(t.RelativePath), kv.Key, StringComparison.OrdinalIgnoreCase));
                if (jt is not null)
                {
                    templateKey = jt.Key;
                    return true;
                }
            }
        }

        return false;
    }

    private static string BuildStandaloneRelativePath(WorldProject project, string fullPath)
    {
        if (!string.IsNullOrEmpty(project.WorldDirectory))
        {
            string rel = Path.GetRelativePath(project.WorldDirectory, fullPath).Replace('\\', '/');
            if (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel))
            {
                return WorldProject.NormalizeRelativePath(rel);
            }
        }

        string fileName = Path.GetFileName(fullPath);
        string candidate = fileName;
        int suffix = 2;
        while (project.StandaloneFullPaths.ContainsKey(candidate))
        {
            candidate = $"{Path.GetFileNameWithoutExtension(fileName)}_{suffix}{Path.GetExtension(fileName)}";
            suffix++;
        }

        return candidate;
    }

    private readonly Dictionary<string, PreviewOrbitState> TemplatePreviewOrbitStates = new(StringComparer.Ordinal);
    private SharedTemplatePreviewRenderer? SharedPreviewRenderer;
    private WorldProject? SharedPreviewLastProject;

    public SharedTemplatePreviewRenderer GetOrCreateSharedPreviewRenderer(int width, int height)
    {
        WorldProject? current = CurrentProject.Value;
        if (!ReferenceEquals(SharedPreviewLastProject, current))
        {
            SharedPreviewLastProject = current;
            TemplatePreviewOrbitStates.Clear();
            SharedPreviewRenderer?.ClearWorld();
        }

        SharedPreviewRenderer ??= new SharedTemplatePreviewRenderer(width, height);
        return SharedPreviewRenderer;
    }

    public bool TryGetTemplatePreviewOrbitState(string stateKey, out PreviewOrbitState state)
    {
        return TemplatePreviewOrbitStates.TryGetValue(stateKey, out state);
    }

    public void SaveTemplatePreviewOrbitState(string stateKey, PreviewOrbitState state)
    {
        if (!string.IsNullOrEmpty(stateKey))
        {
            TemplatePreviewOrbitStates[stateKey] = state;
        }
    }
}
