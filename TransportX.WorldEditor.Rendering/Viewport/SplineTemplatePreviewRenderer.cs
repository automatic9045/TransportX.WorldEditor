using TransportX.WorldEditor.Core.Models;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Viewport;

/// <summary>
/// On-demand offscreen Direct3D 11 renderer for a single <see cref="Core.Models.Templates.SplineTemplateDocument"/>
/// evaluated along a sample straight or curved spline.
/// </summary>
public sealed class SplineTemplatePreviewRenderer : TemplatePreviewRendererBase
{
    public SplineTemplatePreviewRenderer(int initialWidth = 640, int initialHeight = 480)
        : base("SplineTemplatePreview.xml", initialWidth, initialHeight)
    {
    }

    public void SyncTemplate(WorldProject sourceProject, string templateKey, bool useCurvedSample = false)
    {
        ApplySplineTemplatePreview(sourceProject, templateKey, useCurvedSample);
    }

    protected override bool TryGetPreferredOrbitBounds(out BoundingBox bounds)
    {
        return TryGetSplineOrbitBounds(out bounds);
    }
}
