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
    public SplinePlacementNode? FindSpline(string? splineId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrEmpty(splineId))
        {
            return null;
        }

        for (int i = 0; i < project.Placement.Splines.Count; i++)
        {
            if (string.Equals(project.Placement.Splines[i].Id, splineId, StringComparison.Ordinal))
            {
                return project.Placement.Splines[i];
            }
        }

        return null;
    }

    public SplinePlacementNode? AddSplineAtChunkPose(
        string? templateKey,
        WorldPoseDegreesModel rawPose,
        double initialLength = 50.0,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、スプラインを配置できません。";
            return null;
        }

        WorldPoseDegreesModel normalized = rawPose.Normalized();
        string newId = GenerateNextSplineId(project);
        string? resolvedTemplateKey = ResolvePlacementTemplateKey(templateKey);
        SplinePlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            Origin = SplineOriginModel.FromChunk(normalized.Chunk, normalized.LocalPose),
            TemplateKey = resolvedTemplateKey,
        };
        created.Curves.Add(new SplineCurveSegment(
            SplineCurveSegmentKind.Straight,
            0.0,
            double.Max(1.0, initialLength),
            null));

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"スプライン '{newId}' を配置",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Splines.Add(created);
                SelectedSplineId.Value = created.Id;
                LastStatusMessage.Value = $"スプライン '{created.Id}' を配置しました。";
            },
            () =>
            {
                RemoveSplineById(project, created.Id);
                if (string.Equals(SelectedSplineId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedSplineId.Value = null;
                }
            }));

        return created;
    }

    public SplinePlacementNode? AddChainedSplineFromOutlet(
        string sourceSplineId,
        string? templateKey = null,
        double initialLength = 50.0,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(sourceSplineId))
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、延長スプラインを追加できません。";
            return null;
        }

        int sourceIndex = FindSplineIndex(project, sourceSplineId);
        if (sourceIndex < 0)
        {
            return null;
        }

        SplinePlacementNode source = project.Placement.Splines[sourceIndex];
        if (NetworkPortOccupancyUtilities.IsSplineOutletOccupied(project.Placement, source.Id))
        {
            LastStatusMessage.Value = $"スプライン '{source.Id}' の終端は既に接続されているため、延長できません。";
            return null;
        }

        string newId = GenerateNextSplineId(project);
        string? resolvedTemplateKey = !string.IsNullOrWhiteSpace(templateKey)
            ? templateKey.Trim()
            : (!string.IsNullOrWhiteSpace(source.TemplateKey) ? source.TemplateKey : ResolvePlacementTemplateKey(null));

        SplinePlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            Origin = SplineOriginModel.FromSpline(source.Id),
            TemplateKey = resolvedTemplateKey,
        };
        created.Curves.Add(new SplineCurveSegment(
            SplineCurveSegmentKind.Straight,
            0.0,
            double.Max(1.0, initialLength),
            null));

        int insertIndex = sourceIndex + 1;
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"'{source.Id}' から延長スプライン '{newId}' (IntoSpline) を追加",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                int bounded = int.Clamp(insertIndex, 0, project.Placement.Splines.Count);
                project.Placement.Splines.Insert(bounded, created);
                SelectedSplineId.Value = created.Id;
                LastStatusMessage.Value = $"'{source.Id}' の先に '{created.Id}' を連結しました。";
            },
            () =>
            {
                RemoveSplineById(project, created.Id);
                if (string.Equals(SelectedSplineId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedSplineId.Value = null;
                }
            }));

        return created;
    }

    public bool RemoveSplinePlacement(string splineId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(splineId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、スプラインを削除できません。";
            return false;
        }

        int index = FindSplineIndex(project, splineId);
        if (index < 0)
        {
            return false;
        }

        SplinePlacementNode removed = project.Placement.Splines[index];
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"スプライン '{splineId}' を削除",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                RemoveSplineById(project, removed.Id);
                if (string.Equals(SelectedSplineId.Value, removed.Id, StringComparison.Ordinal))
                {
                    SelectedSplineId.Value = null;
                }

                if (PendingConnectSourcePort.Value is not null
                    && string.Equals(PendingConnectSourcePort.Value.ElementId, removed.Id, StringComparison.Ordinal))
                {
                    PendingConnectSourcePort.Value = null;
                }

                LastStatusMessage.Value = $"スプライン '{removed.Id}' を削除しました。";
            },
            () =>
            {
                int restoreIdx = int.Clamp(index, 0, project.Placement.Splines.Count);
                project.Placement.Splines.Insert(restoreIdx, removed);
                SelectedSplineId.Value = removed.Id;
            }));

        return true;
    }

    public bool SetSplineOriginPose(
        string splineId,
        ChunkIndexModel chunk,
        PoseDegreesModel pose,
        string? mergeKey = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(splineId))
        {
            return false;
        }

        int index = FindSplineIndex(project, splineId);
        if (index < 0)
        {
            return false;
        }

        SplinePlacementNode current = project.Placement.Splines[index];
        if (current.Origin.Kind != SplineOriginKind.ChunkPose)
        {
            return false;
        }

        WorldPoseDegreesModel oldPose = new(current.Origin.Chunk, current.Origin.Pose);
        WorldPoseDegreesModel rawPose = new(chunk, pose);
        WorldPoseDegreesModel normalized = rawPose.Normalized();
        if (oldPose == normalized)
        {
            return false;
        }

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        string key = mergeKey ?? $"Spline.OriginPose.{splineId}";

        Execute(new MergeableValueCommand<WorldPoseDegreesModel>(
            $"スプライン '{splineId}' の始点座標/回転を変更",
            key,
            InvalidationScope.FullRebuild,
            worldTarget,
            oldPose,
            normalized,
            applied =>
            {
                int curIdx = FindSplineIndex(project, splineId);
                if (0 <= curIdx)
                {
                    SplinePlacementNode target = project.Placement.Splines[curIdx];
                    if (target.Origin.Kind == SplineOriginKind.ChunkPose)
                    {
                        target.Origin = SplineOriginModel.FromChunk(applied.Chunk, applied.LocalPose);
                    }
                }
            }));

        return true;
    }

    public bool SetSplineConnectBezier(string splineId, SplineConnectBezierModel? connectBezier)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(splineId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、ConnectBezier を変更できません。";
            return false;
        }

        int index = FindSplineIndex(project, splineId);
        if (index < 0)
        {
            return false;
        }

        SplinePlacementNode source = project.Placement.Splines[index];
        if (Equals(source.ConnectBezier, connectBezier))
        {
            return false;
        }

        if (connectBezier is not null)
        {
            IReadOnlyList<CompatiblePortCandidate> compatible = SplineAnchorUtilities.FindCompatibleConnectBezierTargets(project, source);
            bool foundCompatible = false;
            for (int i = 0; i < compatible.Count; i++)
            {
                if (compatible[i].PortRef == connectBezier.TargetPort)
                {
                    foundCompatible = true;
                    break;
                }
            }

            if (!foundCompatible)
            {
                LastStatusMessage.Value = $"接続先の進路端子 '{connectBezier.TargetPort.ElementId}' は進路構成が非互換または循環参照になるため接続できません。";
                return false;
            }

            if (NetworkPortOccupancyUtilities.IsPortTargetedByAnotherConnectBezier(project.Placement, connectBezier.TargetPort, splineId))
            {
                LastStatusMessage.Value = "接続先の進路端子には既に別の補間・接続が接続されています。";
                return false;
            }
        }

        SplineConnectBezierModel? oldConnect = source.ConnectBezier;
        SplineConnectBezierModel? newConnect = connectBezier;
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        string desc = newConnect is null
            ? $"スプライン '{splineId}' の補間・接続を解除"
            : $"スプライン '{splineId}' を '{newConnect.TargetPort.ElementId}' へ補間・接続";

        Execute(new DelegateEditorCommand(
            desc,
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                SplinePlacementNode? target = FindSpline(splineId);
                if (target is not null)
                {
                    target.ConnectBezier = newConnect;
                    LastStatusMessage.Value = desc;
                }
            },
            () =>
            {
                SplinePlacementNode? target = FindSpline(splineId);
                if (target is not null)
                {
                    target.ConnectBezier = oldConnect;
                }
            }));

        return true;
    }

    public bool ReplaceSplineSnapshot(
        string splineId,
        SplinePlacementNode updatedSnapshot,
        string description = "スプラインを編集",
        string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(updatedSnapshot);
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(splineId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、スプラインを編集できません。";
            return false;
        }

        SplinePlacementNode? current = FindSpline(splineId);
        if (current is null)
        {
            return false;
        }

        SplinePlacementNode before = SplineAnchorUtilities.DeepCloneSpline(current);
        SplinePlacementNode after = SplineAnchorUtilities.DeepCloneSpline(updatedSnapshot);
        after.Id = current.Id;

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        if (!string.IsNullOrEmpty(mergeKey))
        {
            Execute(new MergeableValueCommand<SplinePlacementNode>(
                description,
                mergeKey,
                InvalidationScope.FullRebuild,
                worldTarget,
                before,
                after,
                applied =>
                {
                    SplinePlacementNode? target = FindSpline(splineId);
                    if (target is not null)
                    {
                        SplineAnchorUtilities.CopySpline(applied, target);
                    }
                }));
        }
        else
        {
            Execute(new DelegateEditorCommand(
                description,
                InvalidationScope.FullRebuild,
                worldTarget,
                () =>
                {
                    SplinePlacementNode? target = FindSpline(splineId);
                    if (target is not null)
                    {
                        SplineAnchorUtilities.CopySpline(after, target);
                    }
                },
                () =>
                {
                    SplinePlacementNode? target = FindSpline(splineId);
                    if (target is not null)
                    {
                        SplineAnchorUtilities.CopySpline(before, target);
                    }
                }));
        }

        return true;
    }

    public JunctionPlacementNode? FindJunction(string? junctionId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrEmpty(junctionId))
        {
            return null;
        }

        for (int i = 0; i < project.Placement.Junctions.Count; i++)
        {
            if (string.Equals(project.Placement.Junctions[i].Id, junctionId, StringComparison.Ordinal))
            {
                return project.Placement.Junctions[i];
            }
        }

        return null;
    }

    public JunctionPlacementNode? AddJunctionAtChunkPose(
        string? templateKey,
        WorldPoseDegreesModel rawPose,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、ジャンクションを配置できません。";
            return null;
        }

        string? resolvedTemplateKey = ResolvePlacementJunctionTemplateKey(templateKey, project);
        if (string.IsNullOrEmpty(resolvedTemplateKey) || !project.JunctionTemplates.ContainsKey(resolvedTemplateKey))
        {
            LastStatusMessage.Value = "配置する JunctionTemplate が見つかりません (先にジャンクションテンプレートを作成してください)。";
            return null;
        }

        WorldPoseDegreesModel normalized = rawPose.Normalized();
        string newId = GenerateNextJunctionId(project);
        JunctionPlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            TemplateKey = resolvedTemplateKey,
            Origin = JunctionOriginModel.FromChunk(normalized.Chunk, normalized.LocalPose),
        };

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"ジャンクション '{newId}' を配置",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Junctions.Add(created);
                SelectedJunctionId.Value = created.Id;
                LastStatusMessage.Value = $"ジャンクション '{created.Id}' を配置しました。";
            },
            () =>
            {
                RemoveJunctionById(project, created.Id);
                if (string.Equals(SelectedJunctionId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedJunctionId.Value = null;
                }
            }));

        return created;
    }

    public JunctionPlacementNode? AddChainedJunctionFromSplineOutlet(
        string sourceSplineId,
        string templateKey,
        string targetPortKey,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(sourceSplineId) || string.IsNullOrWhiteSpace(templateKey) || string.IsNullOrWhiteSpace(targetPortKey))
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、IntoJunction を追加できません。";
            return null;
        }

        SplinePlacementNode? source = FindSpline(sourceSplineId);
        if (source is null)
        {
            return null;
        }

        if (source.ConnectBezier is not null)
        {
            LastStatusMessage.Value = $"スプライン '{source.Id}' は補間・接続を持つため延長できません。";
            return null;
        }

        if (NetworkPortOccupancyUtilities.IsSplineOutletOccupied(project.Placement, source.Id))
        {
            LastStatusMessage.Value = $"スプライン '{source.Id}' の終端は既に接続されています。";
            return null;
        }

        IReadOnlyList<string> compatiblePorts = JunctionAnchorUtilities.FindCompatibleJunctionPortsForSplineOutlet(project, source, templateKey.Trim());
        if (!compatiblePorts.Contains(targetPortKey.Trim(), StringComparer.Ordinal))
        {
            LastStatusMessage.Value = $"テンプレート '{templateKey}' の進路端子 '{targetPortKey}' はスプライン '{source.Id}' と進路構成が互換ではありません。";
            return null;
        }

        string newId = GenerateNextJunctionId(project);
        JunctionPlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            TemplateKey = templateKey.Trim(),
            Origin = JunctionOriginModel.FromSpline(source.Id, targetPortKey.Trim()),
        };

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"ジャンクション '{newId}' を '{source.Id}' 終端から延長追加",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Junctions.Add(created);
                SelectedJunctionId.Value = created.Id;
                LastStatusMessage.Value = $"ジャンクション '{created.Id}' を '{source.Id}' に延長配置しました。";
            },
            () =>
            {
                RemoveJunctionById(project, created.Id);
                if (string.Equals(SelectedJunctionId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedJunctionId.Value = null;
                }
            }));

        return created;
    }

    public JunctionPlacementNode? AddChainedJunctionFromJunctionPort(
        string sourceJunctionId,
        string sourcePortKey,
        string templateKey,
        string targetPortKey,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null
            || string.IsNullOrWhiteSpace(sourceJunctionId)
            || string.IsNullOrWhiteSpace(sourcePortKey)
            || string.IsNullOrWhiteSpace(templateKey)
            || string.IsNullOrWhiteSpace(targetPortKey))
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、ジャンクション延長を追加できません。";
            return null;
        }

        JunctionPlacementNode? sourceJunction = FindJunction(sourceJunctionId);
        if (sourceJunction is null)
        {
            return null;
        }

        IReadOnlyList<string> compatiblePorts = JunctionAnchorUtilities.FindCompatibleJunctionPortsForJunctionPort(
            project,
            sourceJunction,
            sourcePortKey.Trim(),
            templateKey.Trim());
        if (!compatiblePorts.Contains(targetPortKey.Trim(), StringComparer.Ordinal))
        {
            LastStatusMessage.Value = $"進路端子 '{sourceJunctionId}.{sourcePortKey}' から '{templateKey}.{targetPortKey}' への延長は非互換または使用中です。";
            return null;
        }

        string newId = GenerateNextJunctionId(project);
        JunctionPlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            TemplateKey = templateKey.Trim(),
            Origin = JunctionOriginModel.FromJunction(sourceJunction.Id, sourcePortKey.Trim(), targetPortKey.Trim()),
        };

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"ジャンクション '{newId}' を '{sourceJunction.Id}.{sourcePortKey}' から延長追加",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Junctions.Add(created);
                SelectedJunctionId.Value = created.Id;
                LastStatusMessage.Value = $"ジャンクション '{created.Id}' を延長配置しました。";
            },
            () =>
            {
                RemoveJunctionById(project, created.Id);
                if (string.Equals(SelectedJunctionId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedJunctionId.Value = null;
                }
            }));

        return created;
    }

    public SplinePlacementNode? AddChainedSplineFromJunctionPort(
        string sourceJunctionId,
        string sourcePortKey,
        string? templateKey = null,
        double initialLength = 50.0,
        string? key = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(sourceJunctionId) || string.IsNullOrWhiteSpace(sourcePortKey))
        {
            return null;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、延長スプラインを追加できません。";
            return null;
        }

        JunctionPlacementNode? sourceJunction = FindJunction(sourceJunctionId);
        if (sourceJunction is null)
        {
            return null;
        }

        if (JunctionAnchorUtilities.IsJunctionPortOccupied(project.Placement, sourceJunction.Id, sourcePortKey.Trim()))
        {
            LastStatusMessage.Value = $"ジャンクション端子 '{sourceJunction.Id}.{sourcePortKey}' は既に使用中です。";
            return null;
        }

        IReadOnlyList<string> compatibleTemplates = JunctionAnchorUtilities.FindCompatibleSplineTemplatesForJunctionPort(
            project,
            sourceJunction,
            sourcePortKey.Trim());
        string? requestedTemplate = ResolvePlacementTemplateKey(templateKey);
        string? resolvedTemplateKey = !string.IsNullOrEmpty(requestedTemplate) && compatibleTemplates.Contains(requestedTemplate, StringComparer.Ordinal)
            ? requestedTemplate
            : compatibleTemplates.FirstOrDefault();

        if (string.IsNullOrEmpty(resolvedTemplateKey))
        {
            LastStatusMessage.Value = $"ジャンクション端子 '{sourceJunction.Id}.{sourcePortKey}' の進路レイアウトに一致するスプラインテンプレートが見つかりません。";
            return null;
        }

        string newId = GenerateNextSplineId(project);
        SplinePlacementNode created = new()
        {
            Id = newId,
            Key = string.IsNullOrWhiteSpace(key) ? newId : key.Trim(),
            Origin = SplineOriginModel.FromJunction(sourceJunction.Id, sourcePortKey.Trim()),
            TemplateKey = resolvedTemplateKey,
        };
        created.Curves.Add(new SplineCurveSegment(
            SplineCurveSegmentKind.Straight,
            0.0,
            double.Max(1.0, initialLength),
            null));

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"スプライン '{newId}' を '{sourceJunction.Id}.{sourcePortKey}' から延長",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Splines.Add(created);
                SelectedSplineId.Value = created.Id;
                LastStatusMessage.Value = $"スプライン '{created.Id}' を '{sourceJunction.Id}.{sourcePortKey}' に接続しました。";
            },
            () =>
            {
                RemoveSplineById(project, created.Id);
                if (string.Equals(SelectedSplineId.Value, created.Id, StringComparison.Ordinal))
                {
                    SelectedSplineId.Value = null;
                }
            }));

        return created;
    }

    public bool MoveJunctionChunkPose(
        string junctionId,
        WorldPoseDegreesModel rawPose,
        string? mergeKey = null)
    {
        return SetJunctionOriginPose(junctionId, rawPose.Chunk, rawPose.LocalPose, mergeKey);
    }

    public bool SetJunctionOriginPose(
        string junctionId,
        ChunkIndexModel chunk,
        PoseDegreesModel pose,
        string? mergeKey = null)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(junctionId))
        {
            return false;
        }

        int index = FindJunctionIndex(project, junctionId);
        if (index < 0)
        {
            return false;
        }

        JunctionPlacementNode current = project.Placement.Junctions[index];
        if (current.Origin.Kind != JunctionOriginKind.ChunkPose)
        {
            return false;
        }

        WorldPoseDegreesModel oldPose = new(current.Origin.Chunk, current.Origin.Pose);
        WorldPoseDegreesModel normalized = new WorldPoseDegreesModel(chunk, pose).Normalized();
        if (oldPose == normalized)
        {
            return false;
        }

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        string key = mergeKey ?? $"Junction.OriginPose.{junctionId}";

        Execute(new MergeableValueCommand<WorldPoseDegreesModel>(
            $"ジャンクション '{junctionId}' の座標/回転を変更",
            key,
            InvalidationScope.FullRebuild,
            worldTarget,
            oldPose,
            normalized,
            applied =>
            {
                int curIdx = FindJunctionIndex(project, junctionId);
                if (0 <= curIdx)
                {
                    JunctionPlacementNode target = project.Placement.Junctions[curIdx];
                    if (target.Origin.Kind == JunctionOriginKind.ChunkPose)
                    {
                        target.Origin = JunctionOriginModel.FromChunk(applied.Chunk, applied.LocalPose);
                    }
                }
            }));

        return true;
    }

    public bool MutateJunctionPlacement(
        string junctionId,
        string description,
        string? mergeKey,
        Action<JunctionPlacementNode> mutator)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(junctionId))
        {
            return false;
        }

        JunctionPlacementNode? current = FindJunction(junctionId);
        if (current is null)
        {
            return false;
        }

        JunctionPlacementNode draft = JunctionAnchorUtilities.DeepCloneJunctionPlacement(current);
        mutator(draft);
        return ReplaceJunctionSnapshot(junctionId, draft, description, mergeKey);
    }

    public bool ReplaceJunctionSnapshot(
        string junctionId,
        JunctionPlacementNode updatedSnapshot,
        string description = "ジャンクションを編集",
        string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(updatedSnapshot);
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(junctionId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、ジャンクションを編集できません。";
            return false;
        }

        JunctionPlacementNode? current = FindJunction(junctionId);
        if (current is null)
        {
            return false;
        }

        JunctionPlacementNode before = JunctionAnchorUtilities.DeepCloneJunctionPlacement(current);
        JunctionPlacementNode after = JunctionAnchorUtilities.DeepCloneJunctionPlacement(updatedSnapshot);
        after.Id = current.Id;

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        if (!string.IsNullOrEmpty(mergeKey))
        {
            Execute(new MergeableValueCommand<JunctionPlacementNode>(
                description,
                mergeKey,
                InvalidationScope.FullRebuild,
                worldTarget,
                before,
                after,
                applied =>
                {
                    JunctionPlacementNode? target = FindJunction(junctionId);
                    if (target is not null)
                    {
                        JunctionAnchorUtilities.CopyJunctionPlacement(applied, target);
                    }
                }));
        }
        else
        {
            Execute(new DelegateEditorCommand(
                description,
                InvalidationScope.FullRebuild,
                worldTarget,
                () =>
                {
                    JunctionPlacementNode? target = FindJunction(junctionId);
                    if (target is not null)
                    {
                        JunctionAnchorUtilities.CopyJunctionPlacement(after, target);
                    }
                },
                () =>
                {
                    JunctionPlacementNode? target = FindJunction(junctionId);
                    if (target is not null)
                    {
                        JunctionAnchorUtilities.CopyJunctionPlacement(before, target);
                    }
                }));
        }

        return true;
    }

    public bool RemoveJunctionPlacement(string junctionId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(junctionId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、ジャンクションを削除できません。";
            return false;
        }

        int index = FindJunctionIndex(project, junctionId);
        if (index < 0)
        {
            return false;
        }

        JunctionPlacementNode removed = project.Placement.Junctions[index];
        List<(int Index, ExplicitPortConnection Connection)> removedConns = new();
        for (int i = 0; i < project.Placement.Connections.Count; i++)
        {
            ExplicitPortConnection c = project.Placement.Connections[i];
            if (string.Equals(c.From.ElementId, junctionId, StringComparison.Ordinal)
                || string.Equals(c.To.ElementId, junctionId, StringComparison.Ordinal))
            {
                removedConns.Add((i, c));
            }
        }

        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"ジャンクション '{junctionId}' を削除",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                RemoveJunctionById(project, removed.Id);
                for (int i = removedConns.Count - 1; 0 <= i; i--)
                {
                    int ci = removedConns[i].Index;
                    if (0 <= ci && ci < project.Placement.Connections.Count)
                    {
                        project.Placement.Connections.RemoveAt(ci);
                    }
                }

                if (string.Equals(SelectedJunctionId.Value, removed.Id, StringComparison.Ordinal))
                {
                    SelectedJunctionId.Value = null;
                }

                if (PendingConnectSourcePort.Value is not null
                    && string.Equals(PendingConnectSourcePort.Value.ElementId, removed.Id, StringComparison.Ordinal))
                {
                    PendingConnectSourcePort.Value = null;
                }

                LastStatusMessage.Value = $"ジャンクション '{removed.Id}' を削除しました。";
            },
            () =>
            {
                int restoreIdx = int.Clamp(index, 0, project.Placement.Junctions.Count);
                project.Placement.Junctions.Insert(restoreIdx, removed);
                for (int i = 0; i < removedConns.Count; i++)
                {
                    int ci = int.Clamp(removedConns[i].Index, 0, project.Placement.Connections.Count);
                    project.Placement.Connections.Insert(ci, removedConns[i].Connection);
                }

                SelectedJunctionId.Value = removed.Id;
            }));

        return true;
    }

    public bool AddExplicitPortConnection(PortReferenceModel fromPort, PortReferenceModel toPort)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、強制接続を追加できません。";
            return false;
        }

        IReadOnlyList<CompatiblePortCandidate> compatible = JunctionAnchorUtilities.FindCompatibleExplicitConnectTargets(project, fromPort);
        bool valid = false;
        for (int i = 0; i < compatible.Count; i++)
        {
            if (compatible[i].PortRef == toPort)
            {
                valid = true;
                break;
            }
        }

        if (!valid)
        {
            LastStatusMessage.Value = $"進路端子 '{fromPort.ElementId}.{fromPort.PortKey}' と '{toPort.ElementId}.{toPort.PortKey}' は接続できません。";
            return false;
        }

        ExplicitPortConnection conn = new(fromPort, toPort);
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"強制接続 ({fromPort.ElementId} -> {toPort.ElementId})",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                project.Placement.Connections.Add(conn);
                LastStatusMessage.Value = $"進路端子 '{fromPort.ElementId}.{fromPort.PortKey}' と '{toPort.ElementId}.{toPort.PortKey}' を強制接続しました。";
            },
            () =>
            {
                if (0 < project.Placement.Connections.Count && project.Placement.Connections[^1] == conn)
                {
                    project.Placement.Connections.RemoveAt(project.Placement.Connections.Count - 1);
                }
                else
                {
                    project.Placement.Connections.Remove(conn);
                }
            }));

        return true;
    }

    public bool RemoveExplicitPortConnectionForPort(PortReferenceModel port)
    {
        ArgumentNullException.ThrowIfNull(port);
        WorldProject? project = CurrentProject.Value;
        if (project is null)
        {
            return false;
        }

        int index = JunctionAnchorUtilities.FindExplicitConnectionIndexForPort(project.Placement, port);
        if (index < 0)
        {
            LastStatusMessage.Value = $"進路端子 '{port.ElementId}.{port.PortKey}' に解除できる強制接続がありません。";
            return false;
        }

        return RemoveExplicitPortConnection(index);
    }

    public bool RemoveExplicitPortConnection(int index)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || index < 0 || project.Placement.Connections.Count <= index)
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、接続を削除できません。";
            return false;
        }

        ExplicitPortConnection removed = project.Placement.Connections[index];
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"強制接続 ({removed.From.ElementId} -> {removed.To.ElementId}) を解除",
            InvalidationScope.FullRebuild,
            worldTarget,
            () =>
            {
                if (0 <= index && index < project.Placement.Connections.Count)
                {
                    project.Placement.Connections.RemoveAt(index);
                }
            },
            () =>
            {
                int restoreIdx = int.Clamp(index, 0, project.Placement.Connections.Count);
                project.Placement.Connections.Insert(restoreIdx, removed);
            }));

        return true;
    }
}
