using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Validation;
using Xunit;

namespace TransportX.WorldEditor.Tests.Validation;

public sealed class NetworkPortOccupancyUtilitiesTests
{
    private static SplinePlacementNode CreateSpline(string id)
    {
        return new SplinePlacementNode
        {
            Id = id,
            Key = id,
            Origin = new SplineOriginModel(SplineOriginKind.ChunkPose, ChunkIndexModel.Zero, PoseDegreesModel.Identity),
        };
    }

    [Fact]
    public void IsSplineOutletOccupied_ReturnsFalse_WhenNoConnectionReferencesOutlet()
    {
        WorldPlacementDocument placement = new();
        placement.Splines.Add(CreateSpline("s1"));
        placement.Splines.Add(CreateSpline("s2"));

        Assert.False(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(placement, "s1"));
    }

    [Fact]
    public void IsSplineOutletOccupied_DetectsAllFiveOccupancyConditions()
    {
        // 1. Own ConnectBezier
        WorldPlacementDocument p1 = new();
        SplinePlacementNode s1 = CreateSpline("s1");
        s1.ConnectBezier = new SplineConnectBezierModel(new PortReferenceModel("s2", PortTargetKind.SplineInlet), 0.5);
        p1.Splines.Add(s1);
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p1, "s1"));

        // 2. Incoming ConnectBezier targeting s1.Outlet
        WorldPlacementDocument p2 = new();
        p2.Splines.Add(CreateSpline("s1"));
        SplinePlacementNode s2 = CreateSpline("s2");
        s2.ConnectBezier = new SplineConnectBezierModel(new PortReferenceModel("s1", PortTargetKind.SplineOutlet), 0.5);
        p2.Splines.Add(s2);
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p2, "s1"));

        // 3. Extended Spline (FromSplineOutlet)
        WorldPlacementDocument p3 = new();
        p3.Splines.Add(CreateSpline("s1"));
        SplinePlacementNode extSpline = CreateSpline("s2");
        extSpline.Origin = SplineOriginModel.FromSpline("s1");
        p3.Splines.Add(extSpline);
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p3, "s1"));

        // 4. Extended Junction (FromSplineOutlet)
        WorldPlacementDocument p4 = new();
        p4.Splines.Add(CreateSpline("s1"));
        p4.Junctions.Add(new JunctionPlacementNode
        {
            Id = "j1",
            Key = "j1",
            TemplateKey = "J1",
            Origin = JunctionOriginModel.FromSpline("s1", "P0"),
        });
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p4, "s1"));

        // 5. Explicit Network.Connect (both From and To directions)
        WorldPlacementDocument p5From = new();
        p5From.Splines.Add(CreateSpline("s1"));
        p5From.Connections.Add(new ExplicitPortConnection(
            new PortReferenceModel("s1", PortTargetKind.SplineOutlet),
            new PortReferenceModel("j1", PortTargetKind.JunctionPort, "P0")));
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p5From, "s1"));

        WorldPlacementDocument p5To = new();
        p5To.Splines.Add(CreateSpline("s1"));
        p5To.Connections.Add(new ExplicitPortConnection(
            new PortReferenceModel("j1", PortTargetKind.JunctionPort, "P0"),
            new PortReferenceModel("s1", PortTargetKind.SplineOutlet)));
        Assert.True(NetworkPortOccupancyUtilities.IsSplineOutletOccupied(p5To, "s1"));
    }

    [Fact]
    public void IsPortTargetedByAnotherConnectBezier_ExcludesSelfAndMatchesOther()
    {
        WorldPlacementDocument placement = new();
        PortReferenceModel target = new("j1", PortTargetKind.JunctionPort, "P0");
        SplinePlacementNode s1 = CreateSpline("s1");
        s1.ConnectBezier = new SplineConnectBezierModel(target, 0.5);
        placement.Splines.Add(s1);

        Assert.False(NetworkPortOccupancyUtilities.IsPortTargetedByAnotherConnectBezier(placement, target, "s1"));
        Assert.True(NetworkPortOccupancyUtilities.IsPortTargetedByAnotherConnectBezier(placement, target, "s2"));
    }
}
