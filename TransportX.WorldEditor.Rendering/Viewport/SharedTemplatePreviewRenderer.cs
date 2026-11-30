using System;
using System.Collections.Generic;
using System.Numerics;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Worlds;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Viewport;

/// <summary>
/// Single reusable offscreen Direct3D 11 renderer shared across all spline and junction template
/// editor tabs so switching tabs reuses the D3D11 device, PBR pipelines, and loaded model cache
/// instead of reinitializing them on every tab activation.
/// </summary>
public sealed class SharedTemplatePreviewRenderer : TemplatePreviewRendererBase
{
    private const string PreviewSplineId = "__tpl_preview_spline";
    private const string PreviewJunctionId = "__tpl_preview_junction";

    private bool IsShowingJunction;

    public SharedTemplatePreviewRenderer(int initialWidth = 640, int initialHeight = 480)
        : base("TemplatePreview.xml", initialWidth, initialHeight)
    {
    }

    public void SyncSplineTemplate(WorldProject sourceProject, string templateKey, bool useCurvedSample = false)
    {
        ArgumentNullException.ThrowIfNull(sourceProject);
        ArgumentNullException.ThrowIfNull(templateKey);

        IsShowingJunction = false;
        if (!sourceProject.SplineTemplates.TryGetValue(templateKey, out SplineTemplateDocument? templateDoc))
        {
            ClearPreviewWorld();
            return;
        }

        WorldProject preview = CreateBasePreviewProject(sourceProject);
        preview.SplineTemplates[templateDoc.Key] = templateDoc;

        SplinePlacementNode sampleSpline = new()
        {
            Id = PreviewSplineId,
            Key = "PreviewSpline",
            TemplateKey = templateDoc.Key,
            Origin = useCurvedSample
                ? SplineOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.FromTranslation(117.0, 0.0, 100.0))
                : SplineOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.FromTranslation(125.0, 0.0, 100.0)),
        };

        if (useCurvedSample)
        {
            sampleSpline.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, 12.0));
            sampleSpline.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.ByRadius, 40.0, 28.0));
            sampleSpline.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.ByRadius, -40.0, 22.0));
        }
        else
        {
            sampleSpline.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, 50.0));
        }

        preview.Placement.Splines.Add(sampleSpline);
        ApplyPreviewProject(preview);
    }

    public void SyncJunctionTemplate(WorldProject sourceProject, string templateKey)
    {
        ArgumentNullException.ThrowIfNull(sourceProject);
        ArgumentNullException.ThrowIfNull(templateKey);

        IsShowingJunction = true;
        if (!sourceProject.JunctionTemplates.TryGetValue(templateKey, out JunctionTemplateDocument? templateDoc))
        {
            ClearPreviewWorld();
            return;
        }

        WorldProject preview = CreateBasePreviewProject(sourceProject);
        JunctionTemplateDocument clonedTemplate = JunctionAnchorUtilities.DeepCloneJunctionTemplate(templateDoc);
        preview.JunctionTemplates[clonedTemplate.Key] = clonedTemplate;

        preview.Placement.Junctions.Add(new JunctionPlacementNode
        {
            Id = PreviewJunctionId,
            Key = "PreviewJunction",
            TemplateKey = clonedTemplate.Key,
            Origin = JunctionOriginModel.FromChunk(ChunkIndexModel.Zero, PoseDegreesModel.Identity),
        });

        ApplyPreviewProject(preview);
    }

    public void ClearWorld()
    {
        ClearPreviewWorld();
    }

    protected override bool TryGetPreferredOrbitBounds(out BoundingBox bounds)
    {
        if (IsShowingJunction)
        {
            foreach (JunctionRenderEntry entry in World.Junctions)
            {
                bounds = entry.LocalBounds;
                return true;
            }
        }
        else
        {
            foreach (SplineRenderEntry entry in World.Splines)
            {
                IReadOnlyList<Vector3> pts = entry.PrimaryChunkCenterlinePoints;
                if (0 < pts.Count)
                {
                    Vector3 chunkOffset = new(
                        entry.PrimaryChunk.X * 250.0f,
                        0.0f,
                        entry.PrimaryChunk.Z * 250.0f);
                    Vector3 min = pts[0] + chunkOffset;
                    Vector3 max = pts[0] + chunkOffset;
                    for (int i = 1; i < pts.Count; i++)
                    {
                        Vector3 p = pts[i] + chunkOffset;
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                    }

                    Vector3 padding = new(6.0f, 3.0f, 6.0f);
                    bounds = new BoundingBox(min - padding, max + padding);
                    return true;
                }
            }
        }

        bounds = default;
        return false;
    }
}
