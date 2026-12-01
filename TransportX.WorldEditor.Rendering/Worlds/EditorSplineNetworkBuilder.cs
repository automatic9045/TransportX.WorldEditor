using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using BepuPhysics.Constraints;
using TransportX.Collections;
using TransportX.Diagnostics;
using TransportX.Extensions.Mathematics;
using TransportX.Extensions.Network.Elements;
using TransportX.Extensions.Network.Paths;
using TransportX.Extensions.Utilities;
using TransportX.Mathematics;
using TransportX.Network;
using TransportX.Physics;
using TransportX.Rendering;
using TransportX.Rendering.Backend;
using TransportX.Rendering.Procedural;
using TransportX.Spatial;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace TransportX.WorldEditor.Rendering.Worlds;

/// <summary>
/// Builds live <see cref="SplineBase"/> segments, cross-section extrusions, and spline props inside <see cref="EditorWorld"/>
/// using TransportX's own <see cref="SplineFactory"/> and <see cref="CrossSection"/> pipeline.
/// </summary>
public static partial class EditorSplineNetworkBuilder
{
    public static BuiltSplineNetworkResult Build(
        WorldProject project,
        EditorWorld world,
        IGraphicsHost graphicsHost,
        IPhysicsHost physicsHost,
        IModelCollection models,
        IErrorCollector errorCollector)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(graphicsHost);
        ArgumentNullException.ThrowIfNull(physicsHost);
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(errorCollector);

        BuiltSplineNetworkResult result = new();

        HashSet<IModel> sharedBundleModels = CollectSharedBundleModels(models);
        Dictionary<string, LaneTrafficType> trafficTypes = new(StringComparer.Ordinal);
        Dictionary<string, LaneTrafficGroup> trafficGroups = new(StringComparer.Ordinal);
        Dictionary<LaneTrafficGroup, Vector4> groupColors = new();
        BuildLaneTraffic(project, trafficTypes, trafficGroups, groupColors);

        Dictionary<string, LaneLayout> runtimeLayouts = BuildRuntimeLaneLayouts(project, trafficGroups);
        Dictionary<string, CrossSection> runtimeCrossSections = BuildRuntimeCrossSections(project, graphicsHost, errorCollector, result);

        Dictionary<string, SplinePlacementNode> nodeMap = new(StringComparer.Ordinal);
        foreach (SplinePlacementNode splineNode in project.Placement.Splines)
        {
            nodeMap.TryAdd(splineNode.Id, splineNode);
        }

        Dictionary<string, JunctionPlacementNode> junctionMap = new(StringComparer.Ordinal);
        foreach (JunctionPlacementNode junctionNode in project.Placement.Junctions)
        {
            junctionMap.TryAdd(junctionNode.Id, junctionNode);
        }

        Dictionary<string, List<SplineBase>> builtSplinesById = new(StringComparer.Ordinal);
        Dictionary<string, Junction> builtJunctionsById = new(StringComparer.Ordinal);
        NetworkTopologicalSortResult sorted = NetworkTopologicalSorter.Sort(project.Placement);

        foreach (NetworkNodeRef nodeRef in sorted.OrderedNodes)
        {
            if (nodeRef.IsJunction)
            {
                if (junctionMap.TryGetValue(nodeRef.Id, out JunctionPlacementNode? jNode))
                {
                    BuildSingleJunction(
                        project,
                        world,
                        jNode,
                        graphicsHost,
                        physicsHost,
                        models,
                        errorCollector,
                        runtimeLayouts,
                        runtimeCrossSections,
                        trafficGroups,
                        groupColors,
                        sharedBundleModels,
                        builtSplinesById,
                        builtJunctionsById,
                        result);
                }

                continue;
            }

            if (nodeMap.TryGetValue(nodeRef.Id, out SplinePlacementNode? node))
            {
                BuildSingleSpline(
                    project,
                    world,
                    node,
                    graphicsHost,
                    physicsHost,
                    models,
                    errorCollector,
                    runtimeLayouts,
                    runtimeCrossSections,
                    groupColors,
                    sharedBundleModels,
                    builtSplinesById,
                    builtJunctionsById,
                    result);
            }
        }

        ConnectExplicitPorts(project, builtSplinesById, builtJunctionsById, errorCollector);
        RefreshPortConnectionStates(result);

        return result;
    }

    private static HashSet<IModel> CollectSharedBundleModels(IModelCollection models)
    {
        HashSet<IModel> set = new(ReferenceEqualityComparer.Instance);
        foreach (IModelBundle bundle in models.Bundles)
        {
            foreach (ModelResourceSet resource in bundle.Models.Values)
            {
                set.Add(resource.Model);
            }
        }

        return set;
    }

    private static void BuildLaneTraffic(
        WorldProject project,
        Dictionary<string, LaneTrafficType> trafficTypes,
        Dictionary<string, LaneTrafficGroup> trafficGroups,
        Dictionary<LaneTrafficGroup, Vector4> groupColors)
    {
        foreach (LaneTrafficTypeDefinition typeDef in project.Init.LaneTraffic.Types)
        {
            if (string.IsNullOrWhiteSpace(typeDef.Key) || trafficTypes.ContainsKey(typeDef.Key))
            {
                continue;
            }

            LaneTrafficType runtimeType = new(typeDef.DisplayName);
            trafficTypes[typeDef.Key] = runtimeType;

            LaneTrafficGroup singleGroup = new(runtimeType);
            trafficGroups[typeDef.Key] = singleGroup;
            groupColors[singleGroup] = ParseColorVector4(typeDef.ColorHex);
        }

        foreach (LaneTrafficGroupDefinition groupDef in project.Init.LaneTraffic.Groups)
        {
            if (string.IsNullOrWhiteSpace(groupDef.Key) || trafficGroups.ContainsKey(groupDef.Key))
            {
                continue;
            }

            List<LaneTrafficType> memberTypes = new();
            foreach (string typeKey in groupDef.TypeKeys)
            {
                if (trafficTypes.TryGetValue(typeKey, out LaneTrafficType? member))
                {
                    memberTypes.Add(member);
                }
            }

            LaneTrafficGroup group = new(memberTypes);
            trafficGroups[groupDef.Key] = group;
            groupColors[group] = ParseColorVector4(groupDef.ColorHex);
        }
    }

    private static Dictionary<string, LaneLayout> BuildRuntimeLaneLayouts(
        WorldProject project,
        IReadOnlyDictionary<string, LaneTrafficGroup> trafficGroups)
    {
        Dictionary<string, LaneLayout> result = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, LaneLayoutDocument> kvp in project.LaneLayouts)
        {
            List<Lane> lanes = new();
            foreach (LaneDefinition laneDef in kvp.Value.Lanes)
            {
                if (!trafficGroups.TryGetValue(laneDef.AllowedTrafficKey, out LaneTrafficGroup? group))
                {
                    group = new();
                }

                FlowDirections directions = laneDef.Directions switch
                {
                    LaneFlowDirections.In => FlowDirections.In,
                    LaneFlowDirections.Out => FlowDirections.Out,
                    _ => FlowDirections.InOut,
                };

                LaneWidth width = new((float)laneDef.LeftWidth, (float)laneDef.RightWidth);
                lanes.Add(new Lane(group, directions, new Vector2((float)laneDef.X, (float)laneDef.Y), width));
            }

            result[kvp.Key] = new LaneLayout(lanes);
        }

        return result;
    }

    private static Dictionary<string, CrossSection> BuildRuntimeCrossSections(
        WorldProject project,
        IGraphicsHost graphicsHost,
        IErrorCollector errorCollector,
        BuiltSplineNetworkResult result)
    {
        Dictionary<string, CrossSection> map = new(StringComparer.Ordinal);
        TextureFactory textureFactory = new(graphicsHost.Context, graphicsHost.WICFactory);

        foreach (KeyValuePair<string, CrossSectionDocument> kvp in project.CrossSections)
        {
            CrossSectionDocument csDoc = kvp.Value;
            string xmlFullPath = Path.Combine(project.WorldDirectory, csDoc.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            string xmlDir = Path.GetDirectoryName(xmlFullPath) ?? project.WorldDirectory;

            Dictionary<string, CrossSectionVertexModel> vertexMap = new(StringComparer.Ordinal);
            foreach (CrossSectionVertexModel v in csDoc.Vertices)
            {
                vertexMap.TryAdd(v.Key, v);
            }

            Dictionary<string, Material> materialMap = new(StringComparer.Ordinal);
            foreach (CrossSectionMaterialModel matModel in csDoc.Materials)
            {
                TextureSlot ormSlot = TextureSlot.Empty;
                try
                {
                    string? occPath = ResolveTexturePath(xmlDir, matModel.OcclusionTexture.Path);
                    string? roughPath = ResolveTexturePath(xmlDir, matModel.RoughnessTexture.Path);
                    string? metalPath = ResolveTexturePath(xmlDir, matModel.MetallicTexture.Path);
                    ID3D11ShaderResourceView? merged = textureFactory.CreateMergedFromFiles(
                        occPath, roughPath, metalPath, true, errorCollector);
                    if (merged is not null)
                    {
                        result.TrackTexture(merged);
                        ormSlot = new TextureSlot(merged, TextureSampleMode.Texture);
                    }
                }
                catch (Exception ex)
                {
                    errorCollector.Report(new Error(ErrorLevel.Warning, $"ORM テクスチャ合成に失敗しました ({matModel.Name}): {ex.Message}", csDoc.RelativePath));
                }

                Vector4 baseColor = ParseColorVector4(matModel.BaseColorHex);
                Vector4 emissive4 = ParseColorVector4(matModel.EmissiveHex);

                Material runtimeMat = new()
                {
                    Name = matModel.Name,
                    BaseColor = baseColor,
                    Metallic = matModel.Metallic,
                    Roughness = matModel.Roughness,
                    Emissive = new Vector3(emissive4.X, emissive4.Y, emissive4.Z) * matModel.EmissiveStrength,
                    BaseColorTexture = LoadTextureSlot(textureFactory, xmlDir, matModel.BaseColorTexture, false, errorCollector, result, csDoc.RelativePath),
                    NormalTexture = LoadTextureSlot(textureFactory, xmlDir, matModel.NormalTexture, true, errorCollector, result, csDoc.RelativePath),
                    ORMTexture = ormSlot,
                    EmissiveTexture = LoadTextureSlot(textureFactory, xmlDir, matModel.EmissiveTexture, false, errorCollector, result, csDoc.RelativePath),
                };

                materialMap.TryAdd(matModel.Name, runtimeMat);
            }

            Dictionary<string, ColliderMaterial> colliderMap = new(StringComparer.Ordinal);
            foreach (CrossSectionColliderMaterialModel colModel in csDoc.ColliderMaterials)
            {
                SpringSettings spring = new(colModel.SpringFrequency, colModel.SpringDampingRatio);
                colliderMap.TryAdd(colModel.Name, new ColliderMaterial(colModel.FrictionCoefficient, colModel.MaxRecoveryVelocity, spring));
            }

            ColliderMaterial? singleColliderMaterial = null;
            List<CrossSectionSurface> surfaces = new();

            foreach (CrossSectionSurfaceModel surfaceModel in csDoc.Surfaces)
            {
                if (!materialMap.TryGetValue(surfaceModel.MaterialName, out Material? material))
                {
                    errorCollector.Report(new Error(ErrorLevel.Warning, $"CrossSection '{csDoc.Key}' のマテリアル '{surfaceModel.MaterialName}' が見つかりません。", csDoc.RelativePath));
                    continue;
                }

                ColliderMaterial? colMat = null;
                if (!string.IsNullOrEmpty(surfaceModel.ColliderMaterialName))
                {
                    if (!colliderMap.TryGetValue(surfaceModel.ColliderMaterialName, out ColliderMaterial resolvedCol))
                    {
                        errorCollector.Report(new Error(ErrorLevel.Warning, $"CrossSection '{csDoc.Key}' の物理材質 '{surfaceModel.ColliderMaterialName}' が見つかりません。", csDoc.RelativePath));
                        continue;
                    }

                    if (singleColliderMaterial is null)
                    {
                        singleColliderMaterial = resolvedCol;
                    }
                    else if (!singleColliderMaterial.Value.Equals(resolvedCol))
                    {
                        errorCollector.Report(new Error(ErrorLevel.Error, $"CrossSection '{csDoc.Key}' で複数の物理材質が混在しているためコライダーをスキップしました。", csDoc.RelativePath));
                        continue;
                    }

                    colMat = resolvedCol;
                }

                List<CrossSectionVertex> verts = new();
                foreach (string vKey in surfaceModel.VertexKeys)
                {
                    if (!vertexMap.TryGetValue(vKey, out CrossSectionVertexModel? vDef))
                    {
                        continue;
                    }

                    Vector2 pos = new(vDef.X, vDef.Y);
                    Vector2 rawNorm = new(vDef.NormalX, vDef.NormalY);
                    Vector2 norm = 1e-6f < rawNorm.LengthSquared() ? Vector2.Normalize(rawNorm) : Vector2.UnitY;
                    Vector4 color = ParseColorVector4(vDef.ColorHex);
                    CrossSectionVertex vert = new(pos, norm, vDef.U)
                    {
                        Color = color,
                    };
                    verts.Add(vert);
                }

                if (verts.Count < 2)
                {
                    continue;
                }

                surfaces.Add(new CrossSectionSurface(verts, surfaceModel.VInterval, surfaceModel.VOffset, material, colMat));
            }

            map[kvp.Key] = new CrossSection(surfaces);
        }

        return map;
    }

    private static TextureSlot LoadTextureSlot(
        TextureFactory factory,
        string xmlDir,
        CrossSectionTextureSlotModel slotModel,
        bool isLinear,
        IErrorCollector errorCollector,
        BuiltSplineNetworkResult result,
        string sourceFile)
    {
        if (string.IsNullOrWhiteSpace(slotModel.Path))
        {
            return TextureSlot.Empty;
        }

        string fullPath = Path.GetFullPath(Path.Combine(xmlDir, slotModel.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!File.Exists(fullPath))
        {
            errorCollector.Report(new Error(ErrorLevel.Warning, $"断面テクスチャが見つかりません: {slotModel.Path}", sourceFile));
            return TextureSlot.Empty;
        }

        try
        {
            ID3D11ShaderResourceView srv = factory.CreateFromFile(fullPath, isLinear, errorCollector);
            result.TrackTexture(srv);
            TextureSampleMode sampleMode = slotModel.SampleMode switch
            {
                TextureSampleModeModel.None => TextureSampleMode.None,
                TextureSampleModeModel.Screen => TextureSampleMode.Screen,
                _ => TextureSampleMode.Texture,
            };
            return new TextureSlot(srv, sampleMode);
        }
        catch (Exception ex)
        {
            errorCollector.Report(new Error(ErrorLevel.Warning, $"断面テクスチャ '{slotModel.Path}' の読込に失敗しました: {ex.Message}", sourceFile));
            return TextureSlot.Empty;
        }
    }

    private static string? ResolveTexturePath(string xmlDir, string? relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath))
        {
            return null;
        }

        string fullPath = Path.GetFullPath(Path.Combine(xmlDir, relPath.Replace('/', Path.DirectorySeparatorChar)));
        return File.Exists(fullPath) ? fullPath : null;
    }

    private static Vector4 ParseColorVector4(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return Vector4.One;
        }

        try
        {
            System.Drawing.Color c = ColorTranslator.FromHtml(hex);
            return c.ToVector4();
        }
        catch
        {
            return Vector4.One;
        }
    }
}
