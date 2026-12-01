using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dock.Model.Mvvm.Controls;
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
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Services;

namespace TransportX.WorldEditor.ViewModels.Dock;

/// <summary>
/// Origin category of a diagnostic entry shown in <see cref="DiagnosticsToolViewModel"/>.
/// </summary>
public enum DiagnosticOrigin
{
    Parse,
    Validation,
    Runtime,
    Verification,
    BackgroundScript,
}

/// <summary>
/// Row item in <see cref="DiagnosticsToolViewModel"/> unifying parse diagnostics, validation issues, and runtime errors.
/// </summary>
public sealed record DiagnosticEntryViewModel(
    string SeverityLabel,
    string Source,
    string Message,
    string? FilePath = null,
    int Line = 0,
    int Column = 0,
    string? ElementId = null,
    DiagnosticOrigin Origin = DiagnosticOrigin.Parse);

/// <summary>
/// Tool ViewModel displaying parse diagnostics, tampering protection warnings, static validation issues,
/// Mode 2 script verification errors, and live D3D11/model runtime errors.
/// </summary>
public sealed class DiagnosticsToolViewModel : Tool, IDisposable
{
    private readonly WorldWorkspaceService Workspace;
    private readonly CompositeDisposable Disposables = new CompositeDisposable();

    public ObservableCollection<DiagnosticEntryViewModel> Items { get; } = new ObservableCollection<DiagnosticEntryViewModel>();
    public BindableReactiveProperty<string> HeaderSummary { get; }
    public BindableReactiveProperty<DiagnosticEntryViewModel?> SelectedEntry { get; }

    public ReactiveCommand<Unit> NavigateSelectedCommand { get; }
    public ReactiveCommand<Unit> OpenSelectedExternalCommand { get; }

    public event Action<DiagnosticEntryViewModel>? NavigationRequested;

    public DiagnosticsToolViewModel(WorldWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        Workspace = workspace;
        HeaderSummary = new BindableReactiveProperty<string>("診断: エラー 0 件").AddTo(Disposables);
        SelectedEntry = new BindableReactiveProperty<DiagnosticEntryViewModel?>(null).AddTo(Disposables);

        NavigateSelectedCommand = new ReactiveCommand<Unit>(_ =>
        {
            if (SelectedEntry.Value is DiagnosticEntryViewModel entry)
            {
                NavigateToEntry(entry);
            }
        }).AddTo(Disposables);
        OpenSelectedExternalCommand = new ReactiveCommand<Unit>(_ => OpenSelectedExternal()).AddTo(Disposables);

        Workspace.ParseDiagnostics.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Workspace.ValidationIssues.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Workspace.RuntimeErrors.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Workspace.VerificationErrors.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Workspace.BackgroundScriptDiagnostics.Subscribe(_ => Rebuild()).AddTo(Disposables);
        Rebuild();
    }

    public void NavigateToEntry(DiagnosticEntryViewModel entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        NavigationRequested?.Invoke(entry);
    }

    public void OpenSelectedExternal()
    {
        DiagnosticEntryViewModel? entry = SelectedEntry.Value;
        if (entry is null)
        {
            Workspace.LastStatusMessage.Value = "診断項目を選択してください。";
            return;
        }

        string? rawPath = entry.FilePath;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            Workspace.LastStatusMessage.Value = "外部エディタで開けるソースファイルパスがありません。";
            return;
        }

        string resolvedPath = rawPath;
        WorldProject? project = Workspace.CurrentProject.Value;
        if (!Path.IsPathRooted(resolvedPath) && project is not null && !string.IsNullOrWhiteSpace(project.WorldDirectory))
        {
            string combined = Path.GetFullPath(Path.Combine(project.WorldDirectory, resolvedPath));
            if (File.Exists(combined))
            {
                resolvedPath = combined;
            }
            else if (string.Equals(Path.GetFileName(resolvedPath), Path.GetFileName(project.WorldInfoFilePath), StringComparison.OrdinalIgnoreCase)
                && File.Exists(project.WorldInfoFilePath))
            {
                resolvedPath = project.WorldInfoFilePath;
            }
            else
            {
                resolvedPath = combined;
            }
        }

        if (!PlayerLauncherService.OpenInExternalEditor(resolvedPath, out string? errorMessage)
            && !string.IsNullOrEmpty(errorMessage))
        {
            Workspace.LastStatusMessage.Value = errorMessage;
        }
    }

    private void Rebuild()
    {
        Items.Clear();
        int errorCount = 0;
        int verificationCount = Workspace.VerificationErrors.Value.Count;
        WorldProject? project = Workspace.CurrentProject.Value;

        foreach (ParseDiagnostic pd in Workspace.ParseDiagnostics.Value)
        {
            if (pd.Severity == DiagnosticSeverity.Error)
            {
                errorCount++;
            }

            Items.Add(new DiagnosticEntryViewModel(
                pd.Severity.ToString(),
                $"{pd.FilePath}({pd.Line},{pd.Column})",
                pd.Message,
                pd.FilePath,
                pd.Line,
                pd.Column,
                TryExtractElementId(project, pd.FilePath, pd.Message),
                DiagnosticOrigin.Parse));
        }

        foreach (ValidationIssue vi in Workspace.ValidationIssues.Value)
        {
            if (vi.Severity == ValidationSeverity.Error)
            {
                errorCount++;
            }

            TryParseLocation(vi.SourcePath, out string? parsedPath, out int line, out int col);
            Items.Add(new DiagnosticEntryViewModel(
                vi.Severity.ToString(),
                vi.SourcePath ?? vi.Code,
                $"[{vi.Code}] {vi.Message}",
                parsedPath ?? vi.SourcePath,
                line,
                col,
                TryExtractElementId(project, vi.SourcePath, vi.Message),
                DiagnosticOrigin.Validation));
        }

        AddTransportErrors(Workspace.RuntimeErrors.Value, DiagnosticOrigin.Runtime, project, ref errorCount);
        AddTransportErrors(Workspace.VerificationErrors.Value, DiagnosticOrigin.Verification, project, ref errorCount);

        int scriptDiagCount = 0;
        if (verificationCount == 0)
        {
            scriptDiagCount = AddTransportErrors(
                Workspace.BackgroundScriptDiagnostics.Value,
                DiagnosticOrigin.BackgroundScript,
                project,
                ref errorCount);
        }

        Title = 0 < Items.Count ? $"診断 / エラー ({Items.Count})" : "診断 / エラー";
        if (0 < verificationCount)
        {
            HeaderSummary.Value = $"合計 {Items.Count} 件 (エラー: {errorCount} 件 / 検証: {verificationCount} 件)";
        }
        else if (0 < scriptDiagCount)
        {
            HeaderSummary.Value = $"合計 {Items.Count} 件 (エラー: {errorCount} 件 / スクリプト: {scriptDiagCount} 件)";
        }
        else
        {
            HeaderSummary.Value = $"合計 {Items.Count} 件 (エラー: {errorCount} 件)";
        }
    }

    private int AddTransportErrors(
        IReadOnlyList<TransportX.Diagnostics.Error> errors,
        DiagnosticOrigin origin,
        WorldProject? project,
        ref int errorCount)
    {
        int count = 0;
        foreach (TransportX.Diagnostics.Error err in errors)
        {
            count++;
            if (err.Level == TransportX.Diagnostics.ErrorLevel.Error || err.Level == TransportX.Diagnostics.ErrorLevel.Fatal)
            {
                errorCount++;
            }

            TryParseLocation(err.Location, out string? parsedPath, out int line, out int col);
            if (line <= 0 && 0 < err.LineNumber)
            {
                line = err.LineNumber;
                col = err.LinePosition;
            }

            string baseLoc = string.IsNullOrWhiteSpace(err.Location)
                ? string.Empty
                : (0 < err.LineNumber ? $"{err.Location}({err.LineNumber},{err.LinePosition})" : err.Location);

            string sourceLabel = origin switch
            {
                DiagnosticOrigin.Runtime => string.IsNullOrWhiteSpace(baseLoc) ? "Viewport/Runtime" : baseLoc,
                DiagnosticOrigin.Verification => string.IsNullOrWhiteSpace(baseLoc) ? "[検証]" : $"[検証] {baseLoc}",
                DiagnosticOrigin.BackgroundScript => string.IsNullOrWhiteSpace(baseLoc) ? "[スクリプト]" : $"[スクリプト] {baseLoc}",
                _ => baseLoc,
            };

            string message = origin == DiagnosticOrigin.BackgroundScript && !string.IsNullOrWhiteSpace(err.Code)
                ? $"[{err.Code}] {err.Message}"
                : err.Message;

            Items.Add(new DiagnosticEntryViewModel(
                err.Level.ToString(),
                sourceLabel,
                message,
                parsedPath,
                line,
                col,
                TryExtractElementId(project, err.Location, err.Message),
                origin));
        }

        return count;
    }

    private static bool TryParseLocation(string? location, out string? filePath, out int line, out int column)
    {
        filePath = null;
        line = 0;
        column = 0;
        if (string.IsNullOrWhiteSpace(location))
        {
            return false;
        }

        string trimmed = location.Trim();

        int openParen = trimmed.LastIndexOf('(');
        if (0 < openParen && openParen < trimmed.Length - 2 && trimmed.EndsWith(')'))
        {
            string coords = trimmed[(openParen + 1)..^1];
            int commaIdx = coords.IndexOf(',');
            if (0 < commaIdx)
            {
                string lineStr = coords[..commaIdx].Trim();
                string colStr = coords[(commaIdx + 1)..].Trim();
                if (int.TryParse(lineStr, out int parsedLine) && int.TryParse(colStr, out int parsedCol))
                {
                    filePath = trimmed[..openParen].Trim();
                    line = parsedLine;
                    column = parsedCol;
                    return !string.IsNullOrEmpty(filePath);
                }
            }
            else if (int.TryParse(coords.Trim(), out int singleLine))
            {
                filePath = trimmed[..openParen].Trim();
                line = singleLine;
                return !string.IsNullOrEmpty(filePath);
            }
        }

        int colonIdx = trimmed.LastIndexOf(':');
        if (1 < colonIdx && colonIdx < trimmed.Length - 1 && int.TryParse(trimmed[(colonIdx + 1)..], out int colonLine))
        {
            filePath = trimmed[..colonIdx].Trim();
            line = colonLine;
            return !string.IsNullOrEmpty(filePath);
        }

        if (!string.Equals(trimmed, "Viewport/Runtime", StringComparison.Ordinal)
            && (trimmed.Contains('.') || trimmed.Contains('/') || trimmed.Contains('\\')))
        {
            filePath = trimmed;
            return true;
        }

        return false;
    }

    private static string? TryExtractElementId(WorldProject? project, string? source, string? message)
    {
        if (project is null)
        {
            return null;
        }

        foreach (ChunkPropPlacement prop in project.Placement.Props)
        {
            if (ContainsWholeIdentifier(message, prop.Id) || ContainsWholeIdentifier(source, prop.Id))
            {
                return prop.Id;
            }
        }

        foreach (SplinePlacementNode spline in project.Placement.Splines)
        {
            if (ContainsWholeIdentifier(message, spline.Id) || ContainsWholeIdentifier(source, spline.Id))
            {
                return spline.Id;
            }
        }

        foreach (JunctionPlacementNode junction in project.Placement.Junctions)
        {
            if (ContainsWholeIdentifier(message, junction.Id) || ContainsWholeIdentifier(source, junction.Id))
            {
                return junction.Id;
            }
        }

        return null;
    }

    private static bool ContainsWholeIdentifier(string? text, string identifier)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(identifier))
        {
            return false;
        }

        int start = 0;
        while (start < text.Length)
        {
            int idx = text.IndexOf(identifier, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            bool leftBoundary = idx == 0 || (!char.IsLetterOrDigit(text[idx - 1]) && text[idx - 1] != '_');
            int endIdx = idx + identifier.Length;
            bool rightBoundary = endIdx == text.Length || (!char.IsLetterOrDigit(text[endIdx]) && text[endIdx] != '_');
            if (leftBoundary && rightBoundary)
            {
                return true;
            }

            start = endIdx;
        }

        return false;
    }

    public void Dispose()
    {
        Disposables.Dispose();
    }
}
