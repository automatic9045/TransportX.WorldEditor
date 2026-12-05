using System;
using R3;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.ViewModels.Editors;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Offscreen Direct3D 11 3D preview control for <see cref="CrossSectionEditorDocumentViewModel"/>.
/// </summary>
public sealed class CrossSectionPreview3DView : TemplatePreview3DControlBase
{
    private IDisposable? Subscriptions;
    private CrossSectionEditorDocumentViewModel? BoundVm;

    protected override bool IsPreviewActive => BoundVm is not null && BoundVm.Is3DPreviewMode.Value;
    protected override bool ShowNetworkOverlay => false;
    protected override bool ShowColliderOverlay => BoundVm is not null && BoundVm.Show3DColliderOverlay.Value;

    protected override WorldProject? GetProject() => BoundVm?.GetProject();

    protected override TemplatePreviewRendererBase? AcquireSharedRenderer(int width, int height)
    {
        return BoundVm?.GetWorkspace().GetOrCreateSharedPreviewRenderer(width, height);
    }

    protected override void SyncPreviewTemplate(TemplatePreviewRendererBase renderer, WorldProject project)
    {
        if (BoundVm is not null && renderer is SharedTemplatePreviewRenderer sharedRenderer)
        {
            sharedRenderer.SyncCrossSection(project, BoundVm.CrossSectionKey, BoundVm.UseCurvedPreview.Value);
        }
    }

    protected override bool TryLoadOrbitState(out PreviewOrbitState state)
    {
        if (BoundVm is not null)
        {
            return BoundVm.GetWorkspace().TryGetTemplatePreviewOrbitState($"CrossSection:{BoundVm.CrossSectionKey}", out state);
        }

        state = default;
        return false;
    }

    protected override void SaveOrbitState(PreviewOrbitState state)
    {
        if (BoundVm is not null)
        {
            BoundVm.GetWorkspace().SaveTemplatePreviewOrbitState($"CrossSection:{BoundVm.CrossSectionKey}", state);
        }
    }

    protected override void SubscribeToViewModel()
    {
        if (DataContext is not CrossSectionEditorDocumentViewModel vm)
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
        IDisposable s2 = vm.PreviewVersion.Subscribe(_ => MarkTemplateDirtyAndRequestRender());
        IDisposable s3 = vm.UseCurvedPreview.Subscribe(_ => MarkTemplateDirtyAndRequestRender());
        IDisposable s4 = vm.Show3DColliderOverlay.Subscribe(_ =>
        {
            if (vm.Is3DPreviewMode.Value)
            {
                RequestRender();
            }
        });

        Subscriptions = Disposable.Combine(s1, s2, s3, s4);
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
