using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using R3;
using TransportX.Cameras;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Verification;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Rendering.Worlds;
using TransportX.WorldEditor.Services;
using Vanara.PInvoke;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Views.Controls;

public sealed partial class Win32HwndViewportHost
{
    private void OnStartVerificationRequested(WorldProject project)
    {
        if (Renderer is null || Workspace is null)
        {
            if (Workspace is not null)
            {
                Workspace.IsVerificationStarting.Value = false;
                Workspace.ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
                Workspace.VerificationSummaryText.Value = "編集モード";
            }

            return;
        }

        _ = StartVerificationAsync(project);
    }

    private void OnCancelVerificationStartRequested()
    {
        VerificationStartCts?.Cancel();
        if (Workspace is not null && IsStartingVerificationLocal)
        {
            IsStartingVerificationLocal = false;
            Workspace.IsVerificationStarting.Value = false;
            Workspace.ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
            Workspace.VerificationSummaryText.Value = "編集モード";
            Workspace.LastStatusMessage.Value = "スクリプト検証の起動をキャンセルしました。";
        }
    }

    private void CancelInFlightVerificationStart()
    {
        VerificationStartCts?.Cancel();
        VerificationStartCts?.Dispose();
        VerificationStartCts = null;
        IsStartingVerificationLocal = false;
    }

    private async Task StartVerificationAsync(WorldProject project)
    {
        EditorViewportRenderer? renderer = Renderer;
        WorldWorkspaceService? ws = Workspace;
        if (renderer is null || ws is null)
        {
            return;
        }

        CancellationTokenSource? prevCts = VerificationStartCts;
        prevCts?.Cancel();
        prevCts?.Dispose();

        CancellationTokenSource cts = new();
        VerificationStartCts = cts;
        CancellationToken ct = cts.Token;

        IsStartingVerificationLocal = true;
        ws.IsVerificationStarting.Value = true;

        try
        {
            Task? priorTask = InFlightVerificationStartTask;
            if (priorTask is not null)
            {
                try
                {
                    await priorTask;
                }
                catch
                {
                }
            }

            if (ct.IsCancellationRequested || Renderer is null || ChildHwnd == 0)
            {
                return;
            }

            renderer.StopScriptVerification();

            Task<(bool Started, ScriptVerificationRunner Runner, IReadOnlyList<TransportX.Diagnostics.Error> Errors)> workTask =
                Task.Run(() => renderer.PrepareScriptVerificationOnBackground(project));
            InFlightVerificationStartTask = workTask;

            (bool started, ScriptVerificationRunner runner, IReadOnlyList<TransportX.Diagnostics.Error> errors) = await workTask;

            if (ct.IsCancellationRequested || Renderer is null || !ReferenceEquals(Renderer, renderer) || ChildHwnd == 0)
            {
                runner.Dispose();
                if (ReferenceEquals(Workspace, ws))
                {
                    ws.IsVerificationStarting.Value = false;
                    ws.ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
                    ws.VerificationSummaryText.Value = "編集モード";
                    ws.LastStatusMessage.Value = "スクリプト検証の起動をキャンセルしました。";
                }

                return;
            }

            renderer.CommitScriptVerification(runner, started, ws.OverlayFlags.Value);
            LastPublishedVerificationErrorCount = errors.Count;
            IsStartingVerificationLocal = false;
            ws.IsVerificationStarting.Value = false;
            ws.ActiveRenderMode.Value = EditorRenderMode.ScriptVerification;
            ws.SetVerificationErrors(errors);

            bool hasAnyErrors = !started || errors.Any(e =>
                e.Level == TransportX.Diagnostics.ErrorLevel.Error
                || e.Level == TransportX.Diagnostics.ErrorLevel.Fatal);
            ws.LastStatusMessage.Value = hasAnyErrors
                ? $"スクリプト検証で {errors.Count} 件のエラーが検出されました。"
                : "スクリプト検証モードを実行中 (Esc で編集モードへ復帰)";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(Workspace, ws))
            {
                IsStartingVerificationLocal = false;
                ws.IsVerificationStarting.Value = false;
                ws.ActiveRenderMode.Value = EditorRenderMode.EditLivePreview;
                ws.VerificationSummaryText.Value = "編集モード";
                ws.LastStatusMessage.Value = $"スクリプト検証の起動に失敗しました: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(VerificationStartCts, cts))
            {
                VerificationStartCts = null;
            }

            cts.Dispose();
            IsStartingVerificationLocal = false;
            if (ReferenceEquals(Workspace, ws) && ws.IsVerificationStarting.Value)
            {
                ws.IsVerificationStarting.Value = false;
            }
        }
    }

    private void OnStopVerificationRequested()
    {
        if (IsStartingVerificationLocal)
        {
            OnCancelVerificationStartRequested();
            return;
        }

        if (Renderer is null)
        {
            return;
        }

        Renderer.StopScriptVerification();
        LastPublishedVerificationErrorCount = 0;

        if (Workspace is not null)
        {
            Workspace.SetVerificationErrors(Array.Empty<TransportX.Diagnostics.Error>());
            if (Workspace.CurrentProject.Value is WorldProject activeProject)
            {
                Renderer.SyncFromProjectIncremental(activeProject);
                LastLoadedProject = activeProject;
            }
        }
    }
}
