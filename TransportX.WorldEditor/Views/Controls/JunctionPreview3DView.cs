using System;
using R3;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.ViewModels.Editors;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Offscreen Direct3D 11 3D preview control for <see cref="JunctionTemplateEditorDocumentViewModel"/>.
/// </summary>
public sealed class JunctionPreview3DView : TemplatePreview3DControlBase
{
    private IDisposable? Subscriptions;
    private JunctionTemplateEditorDocumentViewModel? BoundVm;

    protected override bool IsPreviewActive => BoundVm is not null && BoundVm.Is3DPreviewMode.Value;
    protected override bool ShowNetworkOverlay => BoundVm is not null && BoundVm.Show3DNetworkOverlay.Value;

    protected override WorldProject? GetProject() => BoundVm?.GetProject();

    protected override TemplatePreviewRendererBase? AcquireSharedRenderer(int width, int height)
    {
        return BoundVm?.GetWorkspace().GetOrCreateSharedPreviewRenderer(width, height);
    }

    protected override void SyncPreviewTemplate(TemplatePreviewRendererBase renderer, WorldProject project)
    {
        if (BoundVm is not null && renderer is SharedTemplatePreviewRenderer sharedRenderer)
        {
            sharedRenderer.SyncJunctionTemplate(project, BoundVm.TemplateKey);
        }
    }

    protected override bool TryLoadOrbitState(out PreviewOrbitState state)
    {
        if (BoundVm is not null)
        {
            return BoundVm.GetWorkspace().TryGetTemplatePreviewOrbitState($"Junction:{BoundVm.TemplateKey}", out state);
        }

        state = default;
        return false;
    }

    protected override void SaveOrbitState(PreviewOrbitState state)
    {
        if (BoundVm is not null)
        {
            BoundVm.GetWorkspace().SaveTemplatePreviewOrbitState($"Junction:{BoundVm.TemplateKey}", state);
        }
    }

    protected override void SubscribeToViewModel()
    {
        if (DataContext is not JunctionTemplateEditorDocumentViewModel vm)
        {
            BoundVm = null;
            return;
        }

        BoundVm = vm;
        vm.Reset3DCameraRequested += OnReset3DCameraRequested;

        IDisposable s1 = vm.Is3DPreviewMode.Subscribe(is3D =>
        {
            UpdateTimerState();
            if (is3D)
            {
                MarkTemplateDirtyAndRequestRender();
            }
        });
        IDisposable s2 = vm.CanvasVersion.Subscribe(_ => MarkTemplateDirtyAndRequestRender());
        IDisposable s3 = vm.Show3DNetworkOverlay.Subscribe(_ =>
        {
            if (vm.Is3DPreviewMode.Value)
            {
                RequestRender();
            }
        });

        Subscriptions = Disposable.Combine(s1, s2, s3);
    }

    protected override void UnsubscribeFromViewModel()
    {
        if (BoundVm is not null)
        {
            BoundVm.Reset3DCameraRequested -= OnReset3DCameraRequested;
        }

        Subscriptions?.Dispose();
        Subscriptions = null;
        BoundVm = null;
    }

    private void OnReset3DCameraRequested()
    {
        ResetCameraAndRequestRender();
    }
}
