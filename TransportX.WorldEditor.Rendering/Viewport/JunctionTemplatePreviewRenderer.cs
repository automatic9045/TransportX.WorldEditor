using TransportX.WorldEditor.Core.Models;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Viewport;

/// <summary>
/// On-demand offscreen Direct3D 11 renderer for a single <see cref="Core.Models.Templates.JunctionTemplateDocument"/>.
/// </summary>
public sealed class JunctionTemplatePreviewRenderer : TemplatePreviewRendererBase
{
    public JunctionTemplatePreviewRenderer(int initialWidth = 640, int initialHeight = 480)
        : base("JunctionTemplatePreview.xml", initialWidth, initialHeight)
    {
    }

    public void SyncTemplate(WorldProject sourceProject, string templateKey)
    {
        ApplyJunctionTemplatePreview(sourceProject, templateKey);
    }

    protected override bool TryGetPreferredOrbitBounds(out BoundingBox bounds)
    {
        return TryGetJunctionOrbitBounds(out bounds);
    }
}
