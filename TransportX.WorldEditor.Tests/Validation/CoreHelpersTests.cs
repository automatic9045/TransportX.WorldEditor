using System;
using System.Collections.Generic;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using Xunit;

namespace TransportX.WorldEditor.Tests.Validation;

public sealed class CoreHelpersTests
{
    [Fact]
    public void WorldProjectCatalogExtensions_CollectsAndSortsResourceKeys()
    {
        WorldProject project = new();
        ModelListDocument ml = new() { RelativePath = "Models.txt" };
        ml.Entries.Add(new ModelListEntry { Key = "Pole", ModelPath = "pole.glb", Collider = ModelColliderSpec.NonCollision() });
        ml.Entries.Add(new ModelListEntry { Key = "Bench", ModelPath = "bench.glb", Collider = ModelColliderSpec.NonCollision() });
        ml.Entries.Add(new ModelListEntry { Key = "Pole", ModelPath = "pole2.glb", Collider = ModelColliderSpec.NonCollision() });
        ml.Entries.Add(new ModelListEntry { Key = "   ", ModelPath = "empty.glb", Collider = ModelColliderSpec.NonCollision() });
        project.ModelLists["Models.txt"] = ml;

        project.CrossSections["RoadB"] = new CrossSectionDocument { Key = "RoadB" };
        project.CrossSections["roadA"] = new CrossSectionDocument { Key = "roadA" };
        project.LaneLayouts["L2"] = new LaneLayoutDocument { Key = "L2" };
        project.LaneLayouts["L1"] = new LaneLayoutDocument { Key = "L1" };
        project.SplineTemplates["S2"] = new SplineTemplateDocument { Key = "S2" };
        project.SplineTemplates["S1"] = new SplineTemplateDocument { Key = "S1" };
        project.JunctionTemplates["J2"] = new JunctionTemplateDocument { Key = "J2" };
        project.JunctionTemplates["J1"] = new JunctionTemplateDocument { Key = "J1" };

        Assert.Equal(["Pole", "Bench"], project.CollectModelKeys(sort: false));
        Assert.Equal(["Bench", "Pole"], project.CollectModelKeys(sort: true));
        Assert.Equal(["roadA", "RoadB"], project.CollectCrossSectionKeys());
        Assert.Equal(["L1", "L2"], project.CollectLaneLayoutKeys());
        Assert.Equal(["S1", "S2"], project.CollectSplineTemplateKeys());
        Assert.Equal(["J1", "J2"], project.CollectJunctionTemplateKeys());
    }

    [Fact]
    public void UniqueKeyUtilities_GeneratesNumberedAllocatedAndFileKeysWithoutCollision()
    {
        string next = UniqueKeyUtilities.GenerateNumberedKey("spline_", ["spline_001", "spline_002"], startIndex: 1, numberFormat: "000");
        Assert.Equal("spline_003", next);

        string caseInsensitive = UniqueKeyUtilities.GenerateNumberedKey("Prop", ["prop1", "PROP2"], comparer: StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Prop3", caseInsensitive);

        HashSet<string> used = new(StringComparer.Ordinal) { "s1" };
        Assert.Equal("s1_2", UniqueKeyUtilities.AllocateUniqueName("s1", used));
        Assert.Equal("s1_3", UniqueKeyUtilities.AllocateUniqueName("s1", used));

        HashSet<string> existingFiles = new(StringComparer.OrdinalIgnoreCase) { "Models.txt", "Models2.txt" };
        Assert.Equal("Models3.txt", UniqueKeyUtilities.BuildUniqueFileName("Models", ".txt", existingFiles.Contains));
    }

    [Fact]
    public void ModelColliderSpec_RequiresVisualModel_MatchesTransportXSpec()
    {
        Assert.False(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.NonCollision));
        Assert.False(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.Box));
        Assert.False(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.Cylinder));
        Assert.False(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.Sphere));

        Assert.True(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.BoundingBox));
        Assert.True(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.ConvexHull));
        Assert.True(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.ClosedModel));
        Assert.True(ModelColliderSpec.RequiresVisualModel(ModelColliderKind.OpenModel));
    }
}
