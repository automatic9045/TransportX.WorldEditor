using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

public sealed partial class CrossSectionEditorDocumentViewModel
{
    private void MoveSelectedVertex(int delta)
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionVertexRow? row = SelectedVertex.Value;
        if (doc is null || row is null)
        {
            return;
        }

        int idx = doc.Vertices.IndexOf(row.Model);
        if (MoveDocListItem(doc.Vertices, idx, delta, $"頂点 '{row.Model.Key}' の順序を変更"))
        {
            SelectedVertex.Value = Vertices.FirstOrDefault(r => ReferenceEquals(r.Model, row.Model));
        }
    }

    private void MoveSelectedSurface(int delta)
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionSurfaceRow? row = SelectedSurface.Value;
        if (doc is null || row is null)
        {
            return;
        }

        int idx = doc.Surfaces.IndexOf(row.Model);
        if (MoveDocListItem(doc.Surfaces, idx, delta, $"Surface[{idx}] の順序を変更"))
        {
            SelectedSurface.Value = Surfaces.FirstOrDefault(r => ReferenceEquals(r.Model, row.Model));
        }
    }

    private void MoveSelectedMaterial(int delta)
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionMaterialModel? mat = SelectedMaterial.Value;
        if (doc is null || mat is null)
        {
            return;
        }

        int idx = doc.Materials.IndexOf(mat);
        if (MoveDocListItem(doc.Materials, idx, delta, $"Material '{mat.Name}' の順序を変更"))
        {
            SelectedMaterial.Value = mat;
        }
    }

    private void MoveSelectedColliderMaterial(int delta)
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionColliderMaterialModel? cm = SelectedColliderMaterial.Value;
        if (doc is null || cm is null)
        {
            return;
        }

        int idx = doc.ColliderMaterials.IndexOf(cm);
        if (MoveDocListItem(doc.ColliderMaterials, idx, delta, $"ColliderMaterial '{cm.Name}' の順序を変更"))
        {
            SelectedColliderMaterial.Value = cm;
        }
    }


    private void AddVertex()
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        int n = doc.Vertices.Count;
        string key = $"V{n}";
        while (doc.Vertices.Any(v => string.Equals(v.Key, key, StringComparison.Ordinal)))
        {
            n++;
            key = $"V{n}";
        }

        float nextX = doc.Vertices.Count == 0 ? 0f : doc.Vertices[^1].X + 1.0f;
        float nextY = doc.Vertices.Count == 0 ? 0f : doc.Vertices[^1].Y;
        CrossSectionVertexModel v = new CrossSectionVertexModel { Key = key, X = nextX, Y = nextY };
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));

        Workspace.Execute(new DelegateEditorCommand(
            $"頂点 '{key}' を追加",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Vertices.Add(v),
            () => doc.Vertices.Remove(v)));

        SelectedVertex.Value = Vertices.LastOrDefault();
    }

    private void RemoveSelectedVertex()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionVertexRow? row = SelectedVertex.Value;
        if (doc is null || row is null)
        {
            return;
        }

        int idx = doc.Vertices.IndexOf(row.Model);
        if (idx < 0)
        {
            return;
        }

        CrossSectionVertexModel removed = row.Model;
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"頂点 '{removed.Key}' を削除",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Vertices.RemoveAt(idx),
            () => doc.Vertices.Insert(idx, removed)));
    }

    private void NormalizeSelectedVertexNormal()
    {
        CrossSectionVertexRow? row = SelectedVertex.Value;
        if (row is null)
        {
            return;
        }

        SetVertexNormalFromCanvas(row.Index, (float)(NormalX.Value ?? 0m), (float)(NormalY.Value ?? 1m));
    }

    private void CommitVertexEdit()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionVertexRow? row = SelectedVertex.Value;
        if (doc is null || row is null)
        {
            return;
        }

        CrossSectionVertexModel model = row.Model;
        string oldKey = model.Key;
        float oldX = model.X;
        float oldY = model.Y;
        float oldNx = model.NormalX;
        float oldNy = model.NormalY;
        float oldU = model.U;
        string oldColor = model.ColorHex;

        string newKey = VertexKey.Value.Trim();
        float newX = (float)(VertexX.Value ?? 0m);
        float newY = (float)(VertexY.Value ?? 0m);
        float newNx = (float)(NormalX.Value ?? 0m);
        float newNy = (float)(NormalY.Value ?? 1m);
        float newU = (float)(VertexU.Value ?? 0m);
        string newColor = string.IsNullOrWhiteSpace(VertexColorHex.Value) ? "#FFFFFF" : VertexColorHex.Value.Trim();

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new DelegateEditorCommand(
                $"頂点 '{oldKey}' を更新",
                InvalidationScope.TemplateDependents,
                target,
                () =>
                {
                    model.Key = newKey;
                    model.X = newX;
                    model.Y = newY;
                    model.NormalX = newNx;
                    model.NormalY = newNy;
                    model.U = newU;
                    model.ColorHex = newColor;
                },
                () =>
                {
                    model.Key = oldKey;
                    model.X = oldX;
                    model.Y = oldY;
                    model.NormalX = oldNx;
                    model.NormalY = oldNy;
                    model.U = oldU;
                    model.ColorHex = oldColor;
                }));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void AddSurface()
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        CrossSectionSurfaceModel s = new CrossSectionSurfaceModel
        {
            MaterialName = doc.Materials.FirstOrDefault()?.Name ?? "Default",
            ColliderMaterialName = doc.ColliderMaterials.FirstOrDefault()?.Name,
        };
        if (2 <= doc.Vertices.Count)
        {
            s.VertexKeys.Add(doc.Vertices[0].Key);
            s.VertexKeys.Add(doc.Vertices[1].Key);
        }

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            "Surface を追加",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Surfaces.Add(s),
            () => doc.Surfaces.Remove(s)));

        SelectedSurface.Value = Surfaces.LastOrDefault();
    }

    private void RemoveSelectedSurface()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionSurfaceRow? row = SelectedSurface.Value;
        if (doc is null || row is null)
        {
            return;
        }

        int idx = doc.Surfaces.IndexOf(row.Model);
        if (idx < 0)
        {
            return;
        }

        CrossSectionSurfaceModel removed = row.Model;
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"Surface[{idx}] を削除",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Surfaces.RemoveAt(idx),
            () => doc.Surfaces.Insert(idx, removed)));
    }

    private void AddVertexRefToSelectedSurface()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionSurfaceRow? row = SelectedSurface.Value;
        string vKey = VertexKeyToAdd.Value;
        if (doc is null || row is null || string.IsNullOrEmpty(vKey))
        {
            return;
        }

        CrossSectionSurfaceModel surface = row.Model;
        int insertIdx = surface.VertexKeys.Count;
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"Surface へ頂点参照 '{vKey}' を追加",
            InvalidationScope.TemplateDependents,
            target,
            () => surface.VertexKeys.Insert(insertIdx, vKey),
            () => surface.VertexKeys.RemoveAt(insertIdx)));
    }

    private void RemoveSelectedVertexRefFromSurface()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionSurfaceRow? row = SelectedSurface.Value;
        int idx = SelectedSurfaceVertexIndex.Value;
        if (doc is null || row is null || idx < 0 || row.Model.VertexKeys.Count <= idx)
        {
            return;
        }

        CrossSectionSurfaceModel surface = row.Model;
        string removedKey = surface.VertexKeys[idx];
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"Surface から頂点参照 '{removedKey}' を削除",
            InvalidationScope.TemplateDependents,
            target,
            () => surface.VertexKeys.RemoveAt(idx),
            () => surface.VertexKeys.Insert(idx, removedKey)));
    }

    private void CommitSurfaceEdit()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionSurfaceRow? row = SelectedSurface.Value;
        if (doc is null || row is null)
        {
            return;
        }

        CrossSectionSurfaceModel surface = row.Model;
        float oldVi = surface.VInterval;
        float oldVo = surface.VOffset;
        string oldMat = surface.MaterialName;
        string? oldCol = surface.ColliderMaterialName;

        float newVi = (float)(SurfaceVInterval.Value ?? 1m);
        float newVo = (float)(SurfaceVOffset.Value ?? 0m);
        string newMat = SurfaceMaterialName.Value;
        string? newCol = SurfaceColliderOption.Value == "(None)" || string.IsNullOrEmpty(SurfaceColliderOption.Value)
            ? null
            : SurfaceColliderOption.Value;

        if (float.Abs(oldVi - newVi) < 1e-6f
            && float.Abs(oldVo - newVo) < 1e-6f
            && string.Equals(oldMat, newMat, StringComparison.Ordinal)
            && string.Equals(oldCol, newCol, StringComparison.Ordinal))
        {
            return;
        }

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new DelegateEditorCommand(
                $"Surface[{row.Index}] を更新",
                InvalidationScope.TemplateDependents,
                target,
                () =>
                {
                    surface.VInterval = newVi;
                    surface.VOffset = newVo;
                    surface.MaterialName = newMat;
                    surface.ColliderMaterialName = newCol;
                },
                () =>
                {
                    surface.VInterval = oldVi;
                    surface.VOffset = oldVo;
                    surface.MaterialName = oldMat;
                    surface.ColliderMaterialName = oldCol;
                }));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void AddMaterial()
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        CrossSectionMaterialModel mat = new CrossSectionMaterialModel
        {
            Name = $"Material_{doc.Materials.Count + 1}",
        };
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"Material '{mat.Name}' を追加",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Materials.Add(mat),
            () => doc.Materials.Remove(mat)));

        SelectedMaterial.Value = mat;
    }

    private void RemoveSelectedMaterial()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionMaterialModel? mat = SelectedMaterial.Value;
        if (doc is null || mat is null)
        {
            return;
        }

        int idx = doc.Materials.IndexOf(mat);
        if (idx < 0)
        {
            return;
        }

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"Material '{mat.Name}' を削除",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.Materials.RemoveAt(idx),
            () => doc.Materials.Insert(idx, mat)));
    }

    private void CommitMaterialEdit()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionMaterialModel? mat = SelectedMaterial.Value;
        if (doc is null || mat is null)
        {
            return;
        }

        string oldName = mat.Name;
        string oldBase = mat.BaseColorHex;
        float oldMetal = mat.Metallic;
        float oldRough = mat.Roughness;
        string oldEmissive = mat.EmissiveHex;
        float oldEmissiveStr = mat.EmissiveStrength;
        CrossSectionTextureSlotModel oldBc = mat.BaseColorTexture;
        CrossSectionTextureSlotModel oldNm = mat.NormalTexture;
        CrossSectionTextureSlotModel oldOc = mat.OcclusionTexture;
        CrossSectionTextureSlotModel oldRg = mat.RoughnessTexture;
        CrossSectionTextureSlotModel oldMt = mat.MetallicTexture;
        CrossSectionTextureSlotModel oldEm = mat.EmissiveTexture;

        string newName = MaterialName.Value.Trim();
        string newBase = string.IsNullOrWhiteSpace(MaterialBaseColorHex.Value) ? "#FFFFFF" : MaterialBaseColorHex.Value.Trim();
        float newMetal = (float)MaterialMetallic.Value;
        float newRough = (float)MaterialRoughness.Value;
        string newEmissive = string.IsNullOrWhiteSpace(MaterialEmissiveHex.Value) ? "#FFFFFF" : MaterialEmissiveHex.Value.Trim();
        float newEmissiveStr = (float)(MaterialEmissiveStrength.Value ?? 1m);

        CrossSectionTextureSlotModel newBc = MakeSlot(BaseColorTexPath.Value, BaseColorTexMode.Value);
        CrossSectionTextureSlotModel newNm = MakeSlot(NormalTexPath.Value, TextureSampleModeModel.Texture);
        CrossSectionTextureSlotModel newOc = MakeSlot(OcclusionTexPath.Value, TextureSampleModeModel.Texture);
        CrossSectionTextureSlotModel newRg = MakeSlot(RoughnessTexPath.Value, TextureSampleModeModel.Texture);
        CrossSectionTextureSlotModel newMt = MakeSlot(MetallicTexPath.Value, TextureSampleModeModel.Texture);
        CrossSectionTextureSlotModel newEm = MakeSlot(EmissiveTexPath.Value, EmissiveTexMode.Value);

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new DelegateEditorCommand(
                $"Material '{oldName}' を更新",
                InvalidationScope.TemplateDependents,
                target,
                () =>
                {
                    mat.Name = newName;
                    mat.BaseColorHex = newBase;
                    mat.Metallic = newMetal;
                    mat.Roughness = newRough;
                    mat.EmissiveHex = newEmissive;
                    mat.EmissiveStrength = newEmissiveStr;
                    mat.BaseColorTexture = newBc;
                    mat.NormalTexture = newNm;
                    mat.OcclusionTexture = newOc;
                    mat.RoughnessTexture = newRg;
                    mat.MetallicTexture = newMt;
                    mat.EmissiveTexture = newEm;
                },
                () =>
                {
                    mat.Name = oldName;
                    mat.BaseColorHex = oldBase;
                    mat.Metallic = oldMetal;
                    mat.Roughness = oldRough;
                    mat.EmissiveHex = oldEmissive;
                    mat.EmissiveStrength = oldEmissiveStr;
                    mat.BaseColorTexture = oldBc;
                    mat.NormalTexture = oldNm;
                    mat.OcclusionTexture = oldOc;
                    mat.RoughnessTexture = oldRg;
                    mat.MetallicTexture = oldMt;
                    mat.EmissiveTexture = oldEm;
                }));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private async Task BrowseTextureAsync(string slotName)
    {
        WorldProject? project = Workspace.CurrentProject.Value;
        CrossSectionDocument? doc = GetDocument();
        if (project is null || doc is null || SelectedMaterial.Value is null)
        {
            return;
        }

        string xmlDir = Path.GetDirectoryName(Path.Combine(project.WorldDirectory, doc.RelativePath)) ?? project.WorldDirectory;
        string? picked = await DialogService.PickAssetFileAsync(
            $"{slotName} テクスチャを選択",
            xmlDir,
            "Image",
            new string[] { "*.png", "*.jpg", "*.jpeg", "*.dds" });

        if (string.IsNullOrEmpty(picked))
        {
            return;
        }

        string rel = Path.GetRelativePath(xmlDir, picked).Replace('\\', '/');
        switch (slotName)
        {
            case "BaseColor": BaseColorTexPath.Value = rel; break;
            case "Normal": NormalTexPath.Value = rel; break;
            case "Occlusion": OcclusionTexPath.Value = rel; break;
            case "Roughness": RoughnessTexPath.Value = rel; break;
            case "Metallic": MetallicTexPath.Value = rel; break;
            case "Emissive": EmissiveTexPath.Value = rel; break;
        }
    }

    private void AddColliderMaterial()
    {
        CrossSectionDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        CrossSectionColliderMaterialModel cm = new CrossSectionColliderMaterialModel
        {
            Name = $"Collider_{doc.ColliderMaterials.Count + 1}",
        };
        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"ColliderMaterial '{cm.Name}' を追加",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.ColliderMaterials.Add(cm),
            () => doc.ColliderMaterials.Remove(cm)));

        SelectedColliderMaterial.Value = cm;
    }

    private void RemoveSelectedColliderMaterial()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionColliderMaterialModel? cm = SelectedColliderMaterial.Value;
        if (doc is null || cm is null)
        {
            return;
        }

        int idx = doc.ColliderMaterials.IndexOf(cm);
        if (idx < 0)
        {
            return;
        }

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        Workspace.Execute(new DelegateEditorCommand(
            $"ColliderMaterial '{cm.Name}' を削除",
            InvalidationScope.TemplateDependents,
            target,
            () => doc.ColliderMaterials.RemoveAt(idx),
            () => doc.ColliderMaterials.Insert(idx, cm)));
    }

    private void CommitColliderEdit()
    {
        CrossSectionDocument? doc = GetDocument();
        CrossSectionColliderMaterialModel? cm = SelectedColliderMaterial.Value;
        if (doc is null || cm is null)
        {
            return;
        }

        string oldName = cm.Name;
        float oldF = cm.FrictionCoefficient;
        float oldMrv = cm.MaxRecoveryVelocity;
        float oldSf = cm.SpringFrequency;
        float oldSdr = cm.SpringDampingRatio;

        string newName = ColliderName.Value.Trim();
        float newF = (float)(ColliderFriction.Value ?? 1m);
        float newMrv = (float)(ColliderMaxRecovery.Value ?? 5m);
        float newSf = (float)(ColliderSpringFreq.Value ?? 30m);
        float newSdr = (float)(ColliderSpringDamping.Value ?? 1m);

        WorldFileTarget target = new WorldFileTarget(WorldFileKind.CrossSectionXml, WorldProject.NormalizeRelativePath(doc.RelativePath));
        IsCommitting = true;
        try
        {
            Workspace.Execute(new DelegateEditorCommand(
                $"ColliderMaterial '{oldName}' を更新",
                InvalidationScope.TemplateDependents,
                target,
                () =>
                {
                    cm.Name = newName;
                    cm.FrictionCoefficient = newF;
                    cm.MaxRecoveryVelocity = newMrv;
                    cm.SpringFrequency = newSf;
                    cm.SpringDampingRatio = newSdr;
                },
                () =>
                {
                    cm.Name = oldName;
                    cm.FrictionCoefficient = oldF;
                    cm.MaxRecoveryVelocity = oldMrv;
                    cm.SpringFrequency = oldSf;
                    cm.SpringDampingRatio = oldSdr;
                }));
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private static CrossSectionTextureSlotModel MakeSlot(string path, TextureSampleModeModel mode)
    {
        string? trimmed = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
        return trimmed is null && mode == TextureSampleModeModel.Texture
            ? CrossSectionTextureSlotModel.Empty
            : new CrossSectionTextureSlotModel(trimmed, mode);
    }
}
