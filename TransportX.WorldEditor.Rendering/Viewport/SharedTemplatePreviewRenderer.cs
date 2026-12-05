using TransportX.WorldEditor.Core.Models;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Viewport;

/// <summary>
/// Single reusable offscreen Direct3D 11 renderer shared across all spline and junction template
/// editor tabs so switching tabs reuses the D3D11 device, PBR pipelines, and loaded model cache
/// instead of reinitializing them on every tab activation.
/// </summary>
public sealed class SharedTemplatePreviewRenderer : TemplatePreviewRendererBase
{
    private bool IsShowingJunction;

    public SharedTemplatePreviewRenderer(int initialWidth = 640, int initialHeight = 480)
        : base("TemplatePreview.xml", initialWidth, initialHeight)
    {
    }

    public void SyncSplineTemplate(WorldProject sourceProject, string templateKey, bool useCurvedSample = false)
    {
        IsShowingJunction = false;
        ApplySplineTemplatePreview(sourceProject, templateKey, useCurvedSample);
    }

    public void SyncJunctionTemplate(WorldProject sourceProject, string templateKey)
    {
        IsShowingJunction = true;
        ApplyJunctionTemplatePreview(sourceProject, templateKey);
    }

    public void SyncCrossSection(WorldProject sourceProject, string crossSectionKey, bool useCurvedSample = false)
    {
        IsShowingJunction = false;
        ApplyCrossSectionPreview(sourceProject, crossSectionKey, useCurvedSample);
    }

    public void ClearWorld()
    {
        ClearPreviewWorld();
    }

    protected override bool TryGetPreferredOrbitBounds(out BoundingBox bounds)
    {
        return IsShowingJunction
            ? TryGetJunctionOrbitBounds(out bounds)
            : TryGetSplineOrbitBounds(out bounds);
    }
}
