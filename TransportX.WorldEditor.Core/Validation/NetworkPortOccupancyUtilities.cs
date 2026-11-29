using System;
using TransportX.WorldEditor.Core.Models.Placement;

namespace TransportX.WorldEditor.Core.Validation;

/// <summary>
/// Evaluates port and spline-outlet occupancy consistently across placement, UI, and validation layers.
/// </summary>
public static class NetworkPortOccupancyUtilities
{
    /// <summary>
    /// Returns <see langword="true"/> when the outlet of <paramref name="splineId"/> is already
    /// occupied by any of the 5 outgoing/incoming network connection forms:
    /// own <c>ConnectBezier</c>, another spline's <c>ConnectBezier</c> targeting this outlet,
    /// an extended spline (<c>FromSplineOutlet</c>), an extended junction (<c>FromSplineOutlet</c>),
    /// or an explicit forced connection (<c>Network.Connect</c>).
    /// </summary>
    public static bool IsSplineOutletOccupied(WorldPlacementDocument placement, string splineId)
    {
        ArgumentNullException.ThrowIfNull(placement);
        if (string.IsNullOrEmpty(splineId))
        {
            return false;
        }

        for (int i = 0; i < placement.Splines.Count; i++)
        {
            SplinePlacementNode spline = placement.Splines[i];
            if (string.Equals(spline.Id, splineId, StringComparison.Ordinal))
            {
                if (spline.ConnectBezier is not null)
                {
                    return true;
                }

                continue;
            }

            if (spline.Origin.Kind == SplineOriginKind.FromSplineOutlet
                && string.Equals(spline.Origin.SourceNodeId, splineId, StringComparison.Ordinal))
            {
                return true;
            }

            if (spline.ConnectBezier is not null
                && spline.ConnectBezier.TargetPort.Kind == PortTargetKind.SplineOutlet
                && string.Equals(spline.ConnectBezier.TargetPort.ElementId, splineId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < placement.Junctions.Count; i++)
        {
            JunctionPlacementNode junction = placement.Junctions[i];
            if (junction.Origin.Kind == JunctionOriginKind.FromSplineOutlet
                && string.Equals(junction.Origin.SourceNodeId, splineId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < placement.Connections.Count; i++)
        {
            ExplicitPortConnection connection = placement.Connections[i];
            if ((connection.From.Kind == PortTargetKind.SplineOutlet
                    && string.Equals(connection.From.ElementId, splineId, StringComparison.Ordinal))
                || (connection.To.Kind == PortTargetKind.SplineOutlet
                    && string.Equals(connection.To.ElementId, splineId, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> if another spline (other than <paramref name="excludingSplineId"/>)
    /// already targets <paramref name="port"/> via <c>ConnectBezier</c>.
    /// </summary>
    public static bool IsPortTargetedByAnotherConnectBezier(
        WorldPlacementDocument placement,
        PortReferenceModel port,
        string excludingSplineId)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(port);

        for (int i = 0; i < placement.Splines.Count; i++)
        {
            SplinePlacementNode other = placement.Splines[i];
            if (string.Equals(other.Id, excludingSplineId, StringComparison.Ordinal))
            {
                continue;
            }

            if (other.ConnectBezier is not null && other.ConnectBezier.TargetPort == port)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="port"/> participates in any explicit
    /// <c>Network.Connect</c> link.
    /// </summary>
    public static bool IsPortInExplicitConnections(WorldPlacementDocument placement, PortReferenceModel port)
    {
        ArgumentNullException.ThrowIfNull(placement);
        ArgumentNullException.ThrowIfNull(port);

        for (int i = 0; i < placement.Connections.Count; i++)
        {
            ExplicitPortConnection connection = placement.Connections[i];
            if (connection.From == port || connection.To == port)
            {
                return true;
            }
        }

        return false;
    }
}
