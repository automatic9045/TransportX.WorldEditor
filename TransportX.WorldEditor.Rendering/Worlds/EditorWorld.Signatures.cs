using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Numerics;
using System.Text;
using TransportX.Cameras;
using TransportX.Collections;
using TransportX.Dependency;
using TransportX.Environment;
using TransportX.Extensions.Network.Elements;
using TransportX.Network;
using TransportX.Rendering;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Rendering.Assets;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Overlays;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.Worlds;
using Vortice.Mathematics;

using TxDiagnostics = TransportX.Diagnostics;
using TxDirectionalLight = TransportX.Worlds.DirectionalLight;
using TxExtensionsColor = TransportX.Extensions.Utilities.ColorExtensions;

namespace TransportX.WorldEditor.Rendering.Worlds;

public sealed partial class EditorWorld
{
    private static string ComputeNetworkSignature(WorldProject project)
    {
        StringBuilder sb = new();
        foreach (LaneTrafficTypeDefinition t in project.Init.LaneTraffic.Types)
        {
            sb.Append(t.Key).Append('=').Append(t.ColorHex).Append(';');
        }

        foreach (LaneTrafficGroupDefinition g in project.Init.LaneTraffic.Groups)
        {
            sb.Append(g.Key).Append('=').Append(string.Join('|', g.TypeKeys)).Append(',').Append(g.ColorHex).Append(';');
        }

        foreach (LaneLayoutDocument layout in project.LaneLayouts.Values.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            sb.Append("L:").Append(layout.Key).Append(':').Append(layout.Lanes.Count).Append(':');
            foreach (LaneDefinition lane in layout.Lanes)
            {
                sb.Append(lane.AllowedTrafficKey).Append(',').Append((int)lane.Directions)
                  .Append(',').Append(lane.X).Append(',').Append(lane.Y)
                  .Append(',').Append(lane.LeftWidth).Append(',').Append(lane.RightWidth).Append('|');
            }
        }

        foreach (CrossSectionDocument cs in project.CrossSections.Values.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            sb.Append("CS:").Append(cs.Key).Append(':').Append(cs.Vertices.Count).Append(',').Append(cs.Surfaces.Count).Append(',');
            foreach (CrossSectionVertexModel v in cs.Vertices)
            {
                sb.Append(v.Key).Append('@').Append(v.X).Append(',').Append(v.Y)
                  .Append('n').Append(v.NormalX).Append(',').Append(v.NormalY)
                  .Append('u').Append(v.U).Append('c').Append(v.ColorHex).Append(';');
            }

            foreach (CrossSectionSurfaceModel s in cs.Surfaces)
            {
                sb.Append(s.MaterialName).Append('#').Append(s.ColliderMaterialName)
                  .Append('#').Append(s.VInterval).Append(',').Append(s.VOffset)
                  .Append('#').Append(string.Join('+', s.VertexKeys)).Append(';');
            }

            foreach (CrossSectionMaterialModel m in cs.Materials)
            {
                sb.Append("CM:").Append(m.Name).Append('=').Append(m.BaseColorHex)
                  .Append(',').Append(m.Metallic).Append(',').Append(m.Roughness)
                  .Append(',').Append(m.EmissiveHex).Append(',').Append(m.EmissiveStrength)
                  .Append('|').Append(m.BaseColorTexture.Path).Append(':').Append((uint)m.BaseColorTexture.SampleMode)
                  .Append('|').Append(m.NormalTexture.Path)
                  .Append('|').Append(m.OcclusionTexture.Path)
                  .Append('|').Append(m.RoughnessTexture.Path)
                  .Append('|').Append(m.MetallicTexture.Path)
                  .Append('|').Append(m.EmissiveTexture.Path).Append(':').Append((uint)m.EmissiveTexture.SampleMode).Append(';');
            }

            foreach (CrossSectionColliderMaterialModel cm in cs.ColliderMaterials)
            {
                sb.Append("CC:").Append(cm.Name).Append('=').Append(cm.FrictionCoefficient)
                  .Append(',').Append(cm.MaxRecoveryVelocity).Append(',').Append(cm.SpringFrequency)
                  .Append(',').Append(cm.SpringDampingRatio).Append(';');
            }
        }

        foreach (SplineTemplateDocument tpl in project.SplineTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            sb.Append("ST:").Append(tpl.Key).Append('>').Append(tpl.OutletLayoutKey).Append(':');
            foreach (SplineTemplateExtrusionRule ex in tpl.Extrusions)
            {
                sb.Append("STE:").Append(ex.Key).Append('/').Append(ex.CrossSectionKey).Append('/')
                  .Append(ex.OffsetX).Append(',').Append(ex.OffsetY).Append('/')
                  .Append(ex.BaseInterval).Append(',').Append(ex.MaxDeviation).Append(',').Append(ex.MaxAngleDeltaDeg).Append('/')
                  .Append(ex.VIntervalScale).Append(',').Append(ex.VOffset).Append('/')
                  .Append(ex.From).Append(';');
            }

            foreach (SplineTemplatePropRule pr in tpl.Props)
            {
                sb.Append("STP:").Append(pr.Key).Append('/').Append(string.Join(',', pr.ModelKeys)).Append('/')
                  .Append(pr.Pose.X).Append(',').Append(pr.Pose.Y).Append(',').Append(pr.Pose.Z).Append(',')
                  .Append(pr.Pose.RotationX).Append(',').Append(pr.Pose.RotationY).Append(',').Append(pr.Pose.RotationZ).Append('/')
                  .Append(pr.From).Append(',').Append(pr.Span).Append(',').Append(pr.Interval).Append(';');
            }
        }

        foreach (SplinePlacementNode sp in project.Placement.Splines)
        {
            sb.Append("SP:").Append(sp.Id).Append('#').Append(sp.TemplateKey).Append('#')
              .Append((int)sp.Origin.Kind).Append(':').Append(sp.Origin.SourceNodeId).Append(':')
              .Append(sp.Origin.Chunk.X).Append(',').Append(sp.Origin.Chunk.Z).Append(':')
              .Append(sp.Origin.Pose.X).Append(',').Append(sp.Origin.Pose.Y).Append(',').Append(sp.Origin.Pose.Z).Append(',')
              .Append(sp.Origin.Pose.RotationX).Append(',').Append(sp.Origin.Pose.RotationY).Append(',').Append(sp.Origin.Pose.RotationZ).Append('|');

            foreach (SplineCurveSegment c in sp.Curves)
            {
                sb.Append((int)c.Kind).Append(':').Append(c.Value).Append(':').Append(c.Length).Append(':').Append(c.OutputAnchorId).Append(';');
            }

            foreach (SplineGradientSegment g in sp.Gradients)
            {
                sb.Append('G').Append((int)g.Kind).Append(':').Append(g.Delta).Append(':').Append(g.Length).Append(':').Append(g.OutputAnchorId).Append(';');
            }

            foreach (SplineCantSegment ca in sp.Cants)
            {
                sb.Append('K').Append((int)ca.Kind).Append(':').Append(ca.Target).Append(':').Append(ca.Gauge).Append(':').Append(ca.Length).Append(':').Append(ca.OutputAnchorId).Append(';');
            }

            if (sp.ConnectBezier is not null)
            {
                sb.Append("CB:").Append(sp.ConnectBezier.TargetPort.ElementId).Append(':').Append((int)sp.ConnectBezier.TargetPort.Kind)
                  .Append(':').Append(sp.ConnectBezier.TargetPort.PortKey).Append(':').Append(sp.ConnectBezier.HandleScale).Append(':').Append(sp.ConnectBezier.OutputAnchorId).Append(';');
            }

            foreach (SplineInstancePropRule pr in sp.Props)
            {
                sb.Append("IP:").Append(pr.Key).Append('/').Append(string.Join(',', pr.ModelKeys)).Append('/')
                  .Append(pr.Pose.X).Append(',').Append(pr.Pose.Y).Append(',').Append(pr.Pose.Z).Append(',')
                  .Append(pr.Pose.RotationX).Append(',').Append(pr.Pose.RotationY).Append(',').Append(pr.Pose.RotationZ).Append('/')
                  .Append(pr.From.AnchorId).Append('+').Append(pr.From.Offset).Append('/')
                  .Append(pr.Span).Append('/').Append(pr.Interval).Append('/').Append(pr.Count).Append(';');
            }

            foreach (SplineSkipRule sk in sp.PropSkips)
            {
                sb.Append("PS:").Append(sk.Key).Append('/').Append(sk.From?.AnchorId).Append('+').Append(sk.From?.Offset).Append('-').Append(sk.To?.AnchorId).Append('+').Append(sk.To?.Offset).Append(';');
            }

            foreach (CurveExtrusionPlacementRule ex in sp.Extrusions)
            {
                AppendCurveExtrusionSignature(sb, "IE:", ex);
            }

            foreach (SplineSkipRule sk in sp.ExtrusionSkips)
            {
                sb.Append("ES:").Append(sk.Key).Append('/').Append(sk.From?.AnchorId).Append('+').Append(sk.From?.Offset).Append('-').Append(sk.To?.AnchorId).Append('+').Append(sk.To?.Offset).Append(';');
            }
        }

        foreach (JunctionTemplateDocument jt in project.JunctionTemplates.Values.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            sb.Append("JT:").Append(jt.Key).Append(':');
            foreach (JunctionPortDefinition p in jt.Ports)
            {
                sb.Append("P:").Append(p.Key).Append('=').Append(p.LayoutKey).Append('@')
                  .Append(p.Pose.X).Append(',').Append(p.Pose.Y).Append(',').Append(p.Pose.Z).Append(',')
                  .Append(p.Pose.RotationX).Append(',').Append(p.Pose.RotationY).Append(',').Append(p.Pose.RotationZ).Append(';');
            }

            foreach (JunctionRelayDefinition r in jt.Relays)
            {
                sb.Append("R:").Append(r.InputKey).Append("->").Append(r.OutputKey).Append('=').Append(r.LayoutKey).Append('@')
                  .Append(r.Pose.X).Append(',').Append(r.Pose.Y).Append(',').Append(r.Pose.Z).Append(',')
                  .Append(r.Pose.RotationX).Append(',').Append(r.Pose.RotationY).Append(',').Append(r.Pose.RotationZ).Append(';');
            }

            foreach (JunctionPathTemplateModel w in jt.Paths)
            {
                sb.Append("W:").Append(w.Key).Append(':').Append(w.FromPortKey).Append('[').Append(w.FromPinIndex).Append("]->")
                  .Append(w.ToPortKey).Append('[').Append(w.ToPinIndex).Append(']').Append('@').Append(w.AllowedTrafficGroupKey)
                  .Append('#').Append(w.Segments.Count).Append('#').Append(w.WidthSegments.Count).Append(';');
                foreach (JunctionCurveSegment s in w.Segments)
                {
                    sb.Append((int)s.Kind).Append(':')
                      .Append(s.TargetPose.X).Append(',').Append(s.TargetPose.Y).Append(',').Append(s.TargetPose.Z).Append(',')
                      .Append(s.TargetPose.RotationX).Append(',').Append(s.TargetPose.RotationY).Append(',').Append(s.TargetPose.RotationZ).Append(',')
                      .Append(s.HandleScale).Append(',').Append(s.OutputAnchorId).Append(';');
                }

                foreach (JunctionWidthSegment ws in w.WidthSegments)
                {
                    sb.Append((int)ws.Kind).Append(':').Append(ws.LeftWidth).Append(',').Append(ws.RightWidth).Append(',').Append(ws.Length.AnchorId).Append('+').Append(ws.Length.Offset).Append(';');
                }

                foreach (CurvePropPlacementRule pr in w.Props)
                {
                    AppendCurvePropSignature(sb, "WP:", pr);
                }

                foreach (CurveExtrusionPlacementRule ex in w.Extrusions)
                {
                    AppendCurveExtrusionSignature(sb, "WE:", ex);
                }
            }

            foreach (JunctionCurveTemplateModel c in jt.Curves)
            {
                sb.Append("AC:").Append(c.Key).Append(':').Append((int)c.Origin.Kind).Append(':').Append(c.Origin.PortKey).Append('[').Append(c.Origin.PinIndex).Append("]@")
                  .Append(c.Origin.Pose.X).Append(',').Append(c.Origin.Pose.Y).Append(',').Append(c.Origin.Pose.Z).Append(',')
                  .Append(c.Origin.Pose.RotationX).Append(',').Append(c.Origin.Pose.RotationY).Append(',').Append(c.Origin.Pose.RotationZ).Append(';');
                foreach (JunctionCurveSegment s in c.Segments)
                {
                    sb.Append((int)s.Kind).Append(':')
                      .Append(s.TargetPose.X).Append(',').Append(s.TargetPose.Y).Append(',').Append(s.TargetPose.Z).Append(',')
                      .Append(s.TargetPose.RotationX).Append(',').Append(s.TargetPose.RotationY).Append(',').Append(s.TargetPose.RotationZ).Append(',')
                      .Append(s.HandleScale).Append(',').Append(s.OutputAnchorId).Append(';');
                }

                foreach (CurvePropPlacementRule pr in c.Props)
                {
                    AppendCurvePropSignature(sb, "CP:", pr);
                }

                foreach (CurveExtrusionPlacementRule ex in c.Extrusions)
                {
                    AppendCurveExtrusionSignature(sb, "CE:", ex);
                }
            }

            foreach (JunctionStaticPropPlacement spProp in jt.Props)
            {
                sb.Append("JP:").Append(spProp.ModelKey).Append('@')
                  .Append(spProp.Pose.X).Append(',').Append(spProp.Pose.Y).Append(',').Append(spProp.Pose.Z).Append(',')
                  .Append(spProp.Pose.RotationX).Append(',').Append(spProp.Pose.RotationY).Append(',').Append(spProp.Pose.RotationZ).Append(';');
            }
        }

        foreach (JunctionPlacementNode jp in project.Placement.Junctions)
        {
            sb.Append("JN:").Append(jp.Id).Append('#').Append(jp.TemplateKey).Append('#')
              .Append((int)jp.Origin.Kind).Append(':').Append(jp.Origin.SourceNodeId).Append(':').Append(jp.Origin.SourcePortKey).Append(':').Append(jp.Origin.TargetPortKey).Append(':')
              .Append(jp.Origin.Chunk.X).Append(',').Append(jp.Origin.Chunk.Z).Append(':')
              .Append(jp.Origin.Pose.X).Append(',').Append(jp.Origin.Pose.Y).Append(',').Append(jp.Origin.Pose.Z).Append(',')
              .Append(jp.Origin.Pose.RotationX).Append(',').Append(jp.Origin.Pose.RotationY).Append(',').Append(jp.Origin.Pose.RotationZ).Append('|');

            foreach (JunctionStaticPropPlacement pr in jp.Props)
            {
                sb.Append("JIP:").Append(pr.ModelKey).Append('@')
                  .Append(pr.Pose.X).Append(',').Append(pr.Pose.Y).Append(',').Append(pr.Pose.Z).Append(',')
                  .Append(pr.Pose.RotationX).Append(',').Append(pr.Pose.RotationY).Append(',').Append(pr.Pose.RotationZ).Append(';');
            }

            foreach (JunctionPathOverrideModel pov in jp.PathOverrides)
            {
                sb.Append("JPO:").Append(pov.PathKey).Append('=').Append(pov.TrafficDensityFactor).Append('/').Append(pov.Props.Count).Append('/').Append(pov.Extrusions.Count).Append(';');
                foreach (CurvePropPlacementRule pr in pov.Props)
                {
                    AppendCurvePropSignature(sb, "JPOP:", pr);
                }

                foreach (CurveExtrusionPlacementRule ex in pov.Extrusions)
                {
                    AppendCurveExtrusionSignature(sb, "JPOE:", ex);
                }
            }

            foreach (JunctionCurveOverrideModel cov in jp.CurveOverrides)
            {
                sb.Append("JCO:").Append(cov.CurveKey).Append('/').Append(cov.Props.Count).Append('/').Append(cov.Extrusions.Count).Append(';');
                foreach (CurvePropPlacementRule pr in cov.Props)
                {
                    AppendCurvePropSignature(sb, "JCOP:", pr);
                }

                foreach (CurveExtrusionPlacementRule ex in cov.Extrusions)
                {
                    AppendCurveExtrusionSignature(sb, "JCOE:", ex);
                }
            }
        }

        foreach (ExplicitPortConnection conn in project.Placement.Connections)
        {
            sb.Append("CN:").Append(conn.From.ElementId).Append('.').Append((int)conn.From.Kind).Append('.').Append(conn.From.PortKey)
              .Append("->").Append(conn.To.ElementId).Append('.').Append((int)conn.To.Kind).Append('.').Append(conn.To.PortKey).Append(';');
        }

        return sb.ToString();
    }

    private static void AppendCurveExtrusionSignature(StringBuilder sb, string tag, CurveExtrusionPlacementRule ex)
    {
        sb.Append(tag).Append(ex.Key).Append('/').Append(ex.CrossSectionKey).Append('/')
          .Append(ex.OffsetX).Append(',').Append(ex.OffsetY).Append('/')
          .Append(ex.BaseInterval).Append(',').Append(ex.MaxDeviation).Append(',').Append(ex.MaxAngleDeltaDeg).Append('/')
          .Append(ex.VIntervalScale).Append(',').Append(ex.VOffset).Append('/')
          .Append(ex.From.AnchorId).Append('+').Append(ex.From.Offset).Append('-')
          .Append(ex.To?.AnchorId).Append('+').Append(ex.To?.Offset).Append(';');
    }

    private static void AppendCurvePropSignature(StringBuilder sb, string tag, CurvePropPlacementRule pr)
    {
        sb.Append(tag).Append(string.Join(',', pr.ModelKeys)).Append('/')
          .Append(pr.Pose.X).Append(',').Append(pr.Pose.Y).Append(',').Append(pr.Pose.Z).Append(',')
          .Append(pr.Pose.RotationX).Append(',').Append(pr.Pose.RotationY).Append(',').Append(pr.Pose.RotationZ).Append('/')
          .Append(pr.From.AnchorId).Append('+').Append(pr.From.Offset).Append('/')
          .Append(pr.Span).Append('/').Append(pr.Interval).Append('/').Append(pr.Count).Append(';');
    }

    private static string ComputeModelsSignature(WorldProject project)
    {
        System.Text.StringBuilder sb = new();
        sb.Append(project.WorldDirectory).Append('|');
        foreach (Core.Models.Assets.ModelListDocument doc in project.ModelLists.Values)
        {
            sb.Append(doc.RelativePath).Append(':');
            foreach (Core.Models.Assets.ModelListEntry entry in doc.Entries)
            {
                sb.Append(entry.Key).Append('=')
                  .Append(entry.ModelPath).Append('#')
                  .Append((int)entry.Collider.Kind).Append('#')
                  .Append(entry.Collider.MakeLeftHanded).Append('#')
                  .Append(entry.Collider.CollisionModelPath).Append('#')
                  .Append(entry.Collider.SizeX).Append(',')
                  .Append(entry.Collider.SizeY).Append(',')
                  .Append(entry.Collider.SizeZ).Append(';');
            }
        }

        return sb.ToString();
    }
}
