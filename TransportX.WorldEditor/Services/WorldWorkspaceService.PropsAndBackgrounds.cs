using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Environment;
using TransportX.WorldEditor.Core.Models.Init;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Rendering.Interaction;
using TransportX.WorldEditor.Rendering.Verification;
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Csx;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Serialization.Lists;
using TransportX.WorldEditor.Serialization.Storage;
using TransportX.WorldEditor.Serialization.Xml;

namespace TransportX.WorldEditor.Services;

public sealed partial class WorldWorkspaceService
{
    public ChunkPropPlacement? FindProp(string? propId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrEmpty(propId))
        {
            return null;
        }

        for (int i = 0; i < project.Placement.Props.Count; i++)
        {
            if (string.Equals(project.Placement.Props[i].Id, propId, StringComparison.Ordinal))
            {
                return project.Placement.Props[i];
            }
        }

        return null;
    }

    public ChunkPropPlacement? AddPropPlacement(string modelKey, WorldPoseDegreesModel rawPose)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(modelKey))
        {
            return null;
        }

        WorldPoseDegreesModel normalized = rawPose.Normalized();
        string newId = GenerateNextPropId(project);
        ChunkPropPlacement created = new ChunkPropPlacement(newId, modelKey.Trim(), normalized.Chunk, normalized.LocalPose);
        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));

        Execute(new DelegateEditorCommand(
            $"プロップ '{newId}' ({created.ModelKey}) を配置",
            InvalidationScope.SingleElement,
            worldTarget,
            () =>
            {
                project.Placement.Props.Add(created);
                SelectedPropId.Value = created.Id;
            },
            () =>
            {
                RemovePropById(project, created.Id);
                if (string.Equals(SelectedPropId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedPropId.Value = null;
                }
            }));

        return created;
    }

    public bool RemovePropPlacement(string propId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(propId))
        {
            return false;
        }

        int index = -1;
        for (int i = 0; i < project.Placement.Props.Count; i++)
        {
            if (string.Equals(project.Placement.Props[i].Id, propId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return false;
        }

        ChunkPropPlacement removed = project.Placement.Props[index];
        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));

        Execute(new DelegateEditorCommand(
            $"プロップ '{propId}' を削除",
            InvalidationScope.SingleElement,
            worldTarget,
            () =>
            {
                RemovePropById(project, removed.Id);
                if (string.Equals(SelectedPropId.Value, removed.Id, StringComparison.Ordinal))
                {
                    SelectedPropId.Value = null;
                }
            },
            () =>
            {
                int restoreIdx = Math.Clamp(index, 0, project.Placement.Props.Count);
                project.Placement.Props.Insert(restoreIdx, removed);
                SelectedPropId.Value = removed.Id;
            }));

        return true;
    }

    public bool SetPropPose(string propId, WorldPoseDegreesModel newPose, string? mergeKey = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(propId))
        {
            return false;
        }

        int index = FindPropIndex(project, propId);
        if (index < 0)
        {
            return false;
        }

        ChunkPropPlacement current = project.Placement.Props[index];
        WorldPoseDegreesModel oldPose = new WorldPoseDegreesModel(current.Chunk, current.Pose);
        WorldPoseDegreesModel normalized = newPose.Normalized();
        if (oldPose == normalized)
        {
            return false;
        }

        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        string key = mergeKey ?? $"Prop.Pose.{propId}";

        Execute(new MergeableValueCommand<WorldPoseDegreesModel>(
            $"プロップ '{propId}' の座標/回転を変更",
            key,
            InvalidationScope.SingleElement,
            worldTarget,
            oldPose,
            normalized,
            applied =>
            {
                int curIdx = FindPropIndex(project, propId);
                if (0 <= curIdx)
                {
                    ChunkPropPlacement p = project.Placement.Props[curIdx];
                    project.Placement.Props[curIdx] = p with
                    {
                        Chunk = applied.Chunk,
                        Pose = applied.LocalPose,
                    };
                }
            }));

        return true;
    }

    public bool SetPropModelKey(string propId, string newModelKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(propId) || string.IsNullOrWhiteSpace(newModelKey))
        {
            return false;
        }

        int index = FindPropIndex(project, propId);
        if (index < 0)
        {
            return false;
        }

        ChunkPropPlacement oldProp = project.Placement.Props[index];
        string trimmed = newModelKey.Trim();
        if (string.Equals(oldProp.ModelKey, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        Execute(new DelegateEditorCommand(
            $"プロップ '{propId}' のモデルを変更",
            InvalidationScope.SingleElement,
            worldTarget,
            () =>
            {
                int curIdx = FindPropIndex(project, propId);
                if (0 <= curIdx)
                {
                    project.Placement.Props[curIdx] = project.Placement.Props[curIdx] with { ModelKey = trimmed };
                }
            },
            () =>
            {
                int curIdx = FindPropIndex(project, propId);
                if (0 <= curIdx)
                {
                    project.Placement.Props[curIdx] = project.Placement.Props[curIdx] with { ModelKey = oldProp.ModelKey };
                }
            }));

        return true;
    }

    public void SelectProp(string? propId)
    {
        SelectedPropId.Value = propId;
    }

    public void SelectSpline(string? splineId)
    {
        SelectedSplineId.Value = splineId;
    }

    public void SelectJunction(string? junctionId)
    {
        SelectedJunctionId.Value = junctionId;
    }

    public void SelectBackgroundModel(int index)
    {
        WorldProject? project = CurrentProject.Value;
        SelectedBackgroundModelIndex.Value = project is not null && 0 <= index && index < project.Placement.BackgroundModels.Count
            ? index
            : -1;
    }

    public void ClearSelection()
    {
        SelectedPropId.Value = null;
        SelectedSplineId.Value = null;
        SelectedJunctionId.Value = null;
        SelectedBackgroundModelIndex.Value = -1;
        PendingConnectSourcePort.Value = null;
    }

    public bool AddBackgroundModel(string modelKey)
    {
        WorldProject? project = CurrentProject.Value;
        string trimmed = modelKey.Trim();
        if (project is null || string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、背景モデルを追加できません。";
            return false;
        }

        int insertIndex = project.Placement.BackgroundModels.Count;
        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"背景モデル '{trimmed}' を追加",
            InvalidationScope.FullRebuild,
            worldTarget,
            () => project.Placement.BackgroundModels.Add(trimmed),
            () =>
            {
                if (0 <= insertIndex && insertIndex < project.Placement.BackgroundModels.Count)
                {
                    project.Placement.BackgroundModels.RemoveAt(insertIndex);
                }
            }));

        SelectBackgroundModel(project.Placement.BackgroundModels.Count - 1);
        return true;
    }

    public bool RemoveBackgroundModelAt(int index)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || index < 0 || project.Placement.BackgroundModels.Count <= index)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、背景モデルを削除できません。";
            return false;
        }

        string removed = project.Placement.BackgroundModels[index];
        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"背景モデル '{removed}' を削除",
            InvalidationScope.FullRebuild,
            worldTarget,
            () => project.Placement.BackgroundModels.RemoveAt(index),
            () => project.Placement.BackgroundModels.Insert(index, removed)));

        int nextSel = 0 < project.Placement.BackgroundModels.Count
            ? int.Clamp(index, 0, project.Placement.BackgroundModels.Count - 1)
            : -1;
        SelectBackgroundModel(nextSel);
        return true;
    }

    public bool SetBackgroundModelKey(int index, string newModelKey)
    {
        WorldProject? project = CurrentProject.Value;
        string trimmed = newModelKey.Trim();
        if (project is null || string.IsNullOrEmpty(trimmed) || index < 0 || project.Placement.BackgroundModels.Count <= index)
        {
            return false;
        }

        string oldKey = project.Placement.BackgroundModels[index];
        if (string.Equals(oldKey, trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、背景モデルを変更できません。";
            return false;
        }

        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"背景モデル #{index} を '{trimmed}' に変更",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                if (0 <= index && index < project.Placement.BackgroundModels.Count)
                {
                    project.Placement.BackgroundModels[index] = trimmed;
                }
            },
            () =>
            {
                if (0 <= index && index < project.Placement.BackgroundModels.Count)
                {
                    project.Placement.BackgroundModels[index] = oldKey;
                }
            }));

        return true;
    }

    public bool MoveBackgroundModel(int oldIndex, int newIndex)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null
            || oldIndex < 0
            || newIndex < 0
            || project.Placement.BackgroundModels.Count <= oldIndex
            || project.Placement.BackgroundModels.Count <= newIndex
            || oldIndex == newIndex)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、背景モデルの順序を変更できません。";
            return false;
        }

        WorldFileTarget worldTarget = new WorldFileTarget(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"背景モデル #{oldIndex} の順序を変更",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                string item = project.Placement.BackgroundModels[oldIndex];
                project.Placement.BackgroundModels.RemoveAt(oldIndex);
                project.Placement.BackgroundModels.Insert(newIndex, item);
            },
            () =>
            {
                string item = project.Placement.BackgroundModels[newIndex];
                project.Placement.BackgroundModels.RemoveAt(newIndex);
                project.Placement.BackgroundModels.Insert(oldIndex, item);
            }));

        SelectBackgroundModel(newIndex);
        return true;
    }

    public void RequestActivateViewport()
    {
        ActivateViewportRequested?.Invoke();
    }

    public void StartPlacementMode(EditorToolMode mode)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        if (mode == EditorToolMode.PlaceProp && string.IsNullOrWhiteSpace(PlacementModelKey.Value))
        {
            foreach (ModelListDocument list in project.ModelLists.Values)
            {
                string? firstModel = list.Entries.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.Key))?.Key;
                if (!string.IsNullOrEmpty(firstModel))
                {
                    PlacementModelKey.Value = firstModel;
                    break;
                }
            }
        }
        else if (mode == EditorToolMode.PlaceSpline && string.IsNullOrWhiteSpace(PlacementSplineTemplateKey.Value))
        {
            string? firstSpline = project.SplineTemplates.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (!string.IsNullOrEmpty(firstSpline))
            {
                PlacementSplineTemplateKey.Value = firstSpline;
            }
        }
        else if (mode == EditorToolMode.PlaceJunction && string.IsNullOrWhiteSpace(PlacementJunctionTemplateKey.Value))
        {
            string? firstJunc = project.JunctionTemplates.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (!string.IsNullOrEmpty(firstJunc))
            {
                PlacementJunctionTemplateKey.Value = firstJunc;
            }
            else
            {
                LastStatusMessage.Value = "配置可能な JunctionTemplate がありません。アセットブラウザから先に作成してください。";
            }
        }

        ActiveToolMode.Value = mode;
        RequestActivateViewport();
    }

    public void RequestFocusSelectedOrDefault()
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return;
        }

        ChunkPropPlacement? selectedProp = FindProp(SelectedPropId.Value);
        if (selectedProp is not null)
        {
            FocusCameraRequested?.Invoke(new WorldPoseDegreesModel(selectedProp.Chunk, selectedProp.Pose));
            return;
        }

        SplinePlacementNode? selectedSpline = FindSpline(SelectedSplineId.Value);
        if (selectedSpline is not null)
        {
            WorldPoseDegreesModel? resolvedPose = ResolveSplineFocusPose?.Invoke(selectedSpline.Id);
            if (resolvedPose.HasValue)
            {
                FocusCameraRequested?.Invoke(resolvedPose.Value);
                return;
            }

            if (selectedSpline.Origin.Kind == SplineOriginKind.ChunkPose)
            {
                FocusCameraRequested?.Invoke(new WorldPoseDegreesModel(selectedSpline.Origin.Chunk, selectedSpline.Origin.Pose));
                return;
            }
        }

        JunctionPlacementNode? selectedJunction = FindJunction(SelectedJunctionId.Value);
        if (selectedJunction is not null)
        {
            WorldPoseDegreesModel? resolvedPose = ResolveJunctionFocusPose?.Invoke(selectedJunction.Id);
            if (resolvedPose.HasValue)
            {
                FocusCameraRequested?.Invoke(resolvedPose.Value);
                return;
            }

            if (selectedJunction.Origin.Kind == JunctionOriginKind.ChunkPose)
            {
                FocusCameraRequested?.Invoke(new WorldPoseDegreesModel(selectedJunction.Origin.Chunk, selectedJunction.Origin.Pose));
                return;
            }
        }

        FocusCameraRequested?.Invoke(project.Placement.Camera.Pose);
    }
}
