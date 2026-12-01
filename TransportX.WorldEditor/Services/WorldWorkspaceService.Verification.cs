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
    public void RequestJumpToChunk(int chunkX, int chunkZ)
    {
        ChunkJumpRequested?.Invoke(chunkX, chunkZ);
    }

    public void SetRuntimeErrors(IReadOnlyList<TransportX.Diagnostics.Error> errors)
    {
        RuntimeErrors.Value = errors;
    }

    public void SetVerificationErrors(IReadOnlyList<TransportX.Diagnostics.Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        VerificationErrors.Value = errors;

        int errorCount = 0;
        int warningCount = 0;
        foreach (TransportX.Diagnostics.Error err in errors)
        {
            if (err.Level == TransportX.Diagnostics.ErrorLevel.Error || err.Level == TransportX.Diagnostics.ErrorLevel.Fatal)
            {
                errorCount++;
            }
            else if (err.Level == TransportX.Diagnostics.ErrorLevel.Warning)
            {
                warningCount++;
            }
        }

        if (ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
        {
            if (0 < errorCount)
            {
                VerificationSummaryText.Value = $"スクリプト検証モード (エラー: {errorCount} 件, 警告: {warningCount} 件)";
            }
            else if (0 < warningCount)
            {
                VerificationSummaryText.Value = $"スクリプト検証モード (警告: {warningCount} 件)";
            }
            else
            {
                VerificationSummaryText.Value = "スクリプト検証モード (正常実行中 - エラー 0 件)";
            }
        }
    }

    public bool RequestStartScriptVerification()
    {
        if (IsVerificationStarting.Value)
        {
            return false;
        }

        WorldProject? project = CurrentProject.Value;
        if (project is null || project.IsStandalone)
        {
            LastStatusMessage.Value = "スクリプト検証を実行するにはワールドを開いてください。";
            return false;
        }

        WorldProjectSaveResult saveResult = Save(dirtyOnly: true);
        if (0 < saveResult.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error))
        {
            LastStatusMessage.Value = "保存中にエラーが発生したため、スクリプト検証を開始できませんでした。";
            return false;
        }

        VerificationErrors.Value = Array.Empty<TransportX.Diagnostics.Error>();
        ActiveRenderMode.Value = EditorRenderMode.ScriptVerification;
        if (StartVerificationRequested is not null)
        {
            IsVerificationStarting.Value = true;
            VerificationSummaryText.Value = "スクリプト検証モード (起動中...)";
            LastStatusMessage.Value = "スクリプト検証モードをバックグラウンドで準備中...";
            StartVerificationRequested.Invoke(project);
        }
        else
        {
            IsVerificationStarting.Value = false;
            VerificationSummaryText.Value = "スクリプト検証モード";
            LastStatusMessage.Value = "スクリプト検証モードを実行中...";
        }

        return true;
    }

    public void RequestCancelVerificationStart()
    {
        if (!IsVerificationStarting.Value)
        {
            return;
        }

        LastStatusMessage.Value = "スクリプト検証の起動をキャンセルしています...";
        CancelVerificationStartRequested?.Invoke();
    }

    public void RequestStopScriptVerification()
    {
        if (IsVerificationStarting.Value)
        {
            RequestCancelVerificationStart();
            return;
        }

        if (ActiveRenderMode.Value == EditorRenderMode.EditLivePreview
            && VerificationErrors.Value.Count == 0)
        {
            return;
        }

        StopVerificationRequested?.Invoke();
        ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
        VerificationErrors.Value = Array.Empty<TransportX.Diagnostics.Error>();
        VerificationSummaryText.Value = "編集モード";
        LastStatusMessage.Value = "編集モードに戻りました。";
    }

    /// <summary>
    /// Cancels an active verification startup, exits verification mode, or exits active placement/connect/transform tools.
    /// </summary>
    public bool CancelActiveInteraction()
    {
        if (IsVerificationStarting.Value)
        {
            RequestCancelVerificationStart();
            return true;
        }

        if (ActiveRenderMode.Value == EditorRenderMode.ScriptVerification)
        {
            RequestStopScriptVerification();
            return true;
        }

        bool hadActiveTool = PendingConnectSourcePort.Value is not null
            || ActiveToolMode.Value != EditorToolMode.Select;
        if (!hadActiveTool)
        {
            return false;
        }

        PendingConnectSourcePort.Value = null;
        ActiveToolMode.Value = EditorToolMode.Select;
        LastStatusMessage.Value = "選択モードに戻りました。";
        return true;
    }

    internal WorldFileWatcherService FileWatcherService => FileWatcher;

    public ExternalFileReloadResult ReloadExternalFile(string fullPath)
    {
        ArgumentNullException.ThrowIfNull(fullPath);
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return new ExternalFileReloadResult(false, false, false, WorldFileKind.WorldCsx, string.Empty, null, Array.Empty<ParseDiagnostic>());
        }

        ExternalFileReloadResult result = WorldProjectStorage.ReloadExternalFile(project, fullPath);
        if (!result.Handled)
        {
            return result;
        }

        if (result.SkippedDirty)
        {
            LastStatusMessage.Value = result.Message
                ?? $"外部で '{result.RelativePath}' が変更されましたが、未保存の変更を保護するため自動反映をスキップしました。";
            return result;
        }

        if (result.Reloaded)
        {
            string normalizedFull = Path.GetFullPath(fullPath);
            List<ParseDiagnostic> updatedDiags = new();
            foreach (ParseDiagnostic existing in ParseDiagnostics.Value)
            {
                bool matchesFull = !string.IsNullOrWhiteSpace(existing.FilePath)
                    && string.Equals(Path.GetFullPath(existing.FilePath), normalizedFull, StringComparison.OrdinalIgnoreCase);
                if (!matchesFull)
                {
                    updatedDiags.Add(existing);
                }
            }

            updatedDiags.AddRange(result.Diagnostics);
            ParseDiagnostics.Value = updatedDiags;

            RefreshValidation();
            ScheduleBackgroundScriptCompile();
            ProjectRevision.Value++;
            LastStatusMessage.Value = $"外部での変更を自動反映しました: {result.RelativePath}";
        }
        else if (!string.IsNullOrEmpty(result.Message))
        {
            LastStatusMessage.Value = result.Message;
        }

        return result;
    }

    public void ScheduleBackgroundScriptCompile()
    {
        if (!EnableBackgroundScriptCompilation)
        {
            return;
        }

        WorldProject? project = CurrentProject.Value;
        if (project is null || project.IsStandalone)
        {
            return;
        }

        CancellationTokenSource? prevCts;
        long gen;
        CancellationTokenSource nextCts = new();
        lock (BackgroundCompileLock)
        {
            prevCts = BackgroundCompileCts;
            BackgroundCompileCts = nextCts;
            BackgroundCompileGeneration++;
            gen = BackgroundCompileGeneration;
        }

        prevCts?.Cancel();
        prevCts?.Dispose();

        if (project is null)
        {
            IsBackgroundCompiling.Value = false;
            BackgroundScriptDiagnostics.Value = Array.Empty<TransportX.Diagnostics.Error>();
            nextCts.Dispose();
            return;
        }

        ScriptCompileSnapshot snapshot = BackgroundScriptCompiler.CaptureSnapshot(project);
        int debounceMs = BackgroundCompileDebounceMs;
        CancellationToken token = nextCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                if (0 < debounceMs)
                {
                    await Task.Delay(debounceMs, token);
                }

                token.ThrowIfCancellationRequested();
                DispatchToUi(() =>
                {
                    if (gen == Volatile.Read(ref BackgroundCompileGeneration))
                    {
                        IsBackgroundCompiling.Value = true;
                    }
                });

                IReadOnlyList<TransportX.Diagnostics.Error> errors = BackgroundScriptCompiler.Compile(snapshot, token);
                token.ThrowIfCancellationRequested();

                DispatchToUi(() =>
                {
                    if (gen != Volatile.Read(ref BackgroundCompileGeneration))
                    {
                        return;
                    }

                    IsBackgroundCompiling.Value = false;
                    BackgroundScriptDiagnostics.Value = errors;
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                DispatchToUi(() =>
                {
                    if (gen != Volatile.Read(ref BackgroundCompileGeneration))
                    {
                        return;
                    }

                    IsBackgroundCompiling.Value = false;
                    BackgroundScriptDiagnostics.Value = new TransportX.Diagnostics.Error[]
                    {
                        new(TransportX.Diagnostics.ErrorLevel.Error, $"スクリプト事前コンパイルエラー: {ex.Message}", snapshot.WorldCsxFullPath),
                    };
                });
            }
        }, CancellationToken.None);
    }

    public async Task<IReadOnlyList<TransportX.Diagnostics.Error>> RunBackgroundScriptCompileNowAsync(
        CancellationToken cancellationToken = default)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            BackgroundScriptDiagnostics.Value = Array.Empty<TransportX.Diagnostics.Error>();
            return Array.Empty<TransportX.Diagnostics.Error>();
        }

        CancellationTokenSource? prevCts;
        long gen;
        lock (BackgroundCompileLock)
        {
            prevCts = BackgroundCompileCts;
            BackgroundCompileCts = null;
            BackgroundCompileGeneration++;
            gen = BackgroundCompileGeneration;
        }

        prevCts?.Cancel();
        prevCts?.Dispose();

        ScriptCompileSnapshot snapshot = BackgroundScriptCompiler.CaptureSnapshot(project);
        IsBackgroundCompiling.Value = true;
        try
        {
            IReadOnlyList<TransportX.Diagnostics.Error> errors =
                await Task.Run(() => BackgroundScriptCompiler.Compile(snapshot, cancellationToken), cancellationToken);
            if (gen == Volatile.Read(ref BackgroundCompileGeneration))
            {
                BackgroundScriptDiagnostics.Value = errors;
            }

            return errors;
        }
        finally
        {
            if (gen == Volatile.Read(ref BackgroundCompileGeneration))
            {
                IsBackgroundCompiling.Value = false;
            }
        }
    }

    private void StartWatchingProject(WorldProject project)
    {
        FileWatcher.StartWatching(project.WorldDirectory, project.WorldInfoFilePath);
    }

    private void OnExternalFileChanged(string fullPath)
    {
        _ = Task.Run(async () =>
        {
            await WaitForExternalFileUnlockAsync(fullPath);
            DispatchToUi(() => ReloadExternalFile(fullPath));
        });
    }

    private static async Task WaitForExternalFileUnlockAsync(string fullPath)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (!File.Exists(fullPath))
            {
                return;
            }

            try
            {
                using FileStream stream = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(50);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(50);
            }
        }
    }

    private void DispatchToUi(Action action)
    {
        if (UiThreadDispatcher is not null)
        {
            UiThreadDispatcher(action);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
        {
            Dispatcher.UIThread.Post(action);
            return;
        }

        action();
    }
}
