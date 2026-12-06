using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dock.Model.Mvvm.Controls;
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
using TransportX.WorldEditor.Rendering.Viewport;
using TransportX.WorldEditor.Serialization.Diagnostics;
using TransportX.WorldEditor.Services;

namespace TransportX.WorldEditor.ViewModels.Dock;

public sealed partial class InspectorToolViewModel
{
    private void HookSplinePoseCommit(BindableReactiveProperty<decimal?> prop)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingSpline)
            {
                CommitSelectedSplinePose();
            }
        }).AddTo(Disposables);
    }

    private void SyncSelectedSplineFromModel()
    {
        bool prevSync = IsSyncingSpline;
        IsSyncingSpline = true;
        try
        {
            CompatibleConnectTargets.Clear();
            CompatibleChainJunctionPorts.Clear();
            WorldProject? project = Workspace.CurrentProject.Value;
            SplinePlacementNode? spline = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
            if (project is null || spline is null)
            {
                HasSelectedSpline.Value = false;
                SplineTitleText.Value = "スプライン";
                SplineDisplayName.Value = string.Empty;
                SplineKey.Value = string.Empty;
                SplineOriginSummaryText.Value = string.Empty;
                IsSplineChunkPoseOrigin.Value = false;
                HasCompatibleConnectTargets.Value = false;
                HasActiveConnectBezier.Value = false;
                ConnectStatusText.Value = "未接続";
                SelectedConnectTarget.Value = null;
                CanExtendJunctionFromSplineOutlet.Value = false;
                SelectedChainJunctionPortKey.Value = string.Empty;
                UpdateHasAnySelection();
                return;
            }

            if (!string.IsNullOrWhiteSpace(spline.TemplateKey) && !AvailableSplineTemplateKeys.Contains(spline.TemplateKey))
            {
                AvailableSplineTemplateKeys.Add(spline.TemplateKey);
            }

            HasSelectedSpline.Value = true;
            UpdateHasAnySelection();
            string? splineDisplayName = Workspace.GetElementDisplayName(spline.Id);
            SplineTitleText.Value = string.IsNullOrEmpty(splineDisplayName)
                ? "スプライン"
                : $"{splineDisplayName}（スプライン）";
            if (!IsCommittingSpline)
            {
                SplineDisplayName.Value = splineDisplayName ?? string.Empty;
                SplineKey.Value = string.IsNullOrEmpty(spline.Key) ? spline.Id : spline.Key;
                SplineTemplateKey.Value = spline.TemplateKey ?? string.Empty;
                SplinePreBuildUserCode.Value = spline.PreBuildUserCode ?? string.Empty;
            }

            double totalLength = SplineAnchorUtilities.ComputeCurveTotalLength(spline);
            SplineOriginSummaryText.Value = spline.Origin.Kind switch
            {
                SplineOriginKind.ChunkPose => $"独立配置 (全長: {totalLength:0.##}m)",
                SplineOriginKind.FromSplineOutlet => $"延長元: スプライン '{spline.Origin.SourceNodeId}' 終端 (全長: {totalLength:0.##}m)",
                SplineOriginKind.FromJunctionPort => $"延長元: ジャンクション '{spline.Origin.SourceNodeId}.{spline.Origin.SourcePortKey}' (全長: {totalLength:0.##}m)",
                _ => $"{spline.Origin.Kind} ({totalLength:0.##}m)",
            };

            IsSplineChunkPoseOrigin.Value = spline.Origin.Kind == SplineOriginKind.ChunkPose;
            SplineChunkX.Value = spline.Origin.Chunk.X;
            SplineChunkZ.Value = spline.Origin.Chunk.Z;
            SplineLocalX.Value = (decimal)double.Round(spline.Origin.Pose.X, 3);
            SplineLocalY.Value = (decimal)double.Round(spline.Origin.Pose.Y, 3);
            SplineLocalZ.Value = (decimal)double.Round(spline.Origin.Pose.Z, 3);
            SplineRotX.Value = (decimal)double.Round(spline.Origin.Pose.RotationX, 3);
            SplineRotY.Value = (decimal)double.Round(spline.Origin.Pose.RotationY, 3);
            SplineRotZ.Value = (decimal)double.Round(spline.Origin.Pose.RotationZ, 3);

            if (string.IsNullOrWhiteSpace(SelectedChainJunctionTemplateKey.Value)
                || !AvailableJunctionTemplateKeys.Contains(SelectedChainJunctionTemplateKey.Value))
            {
                SelectedChainJunctionTemplateKey.Value = 0 < AvailableJunctionTemplateKeys.Count
                    ? AvailableJunctionTemplateKeys[0]
                    : string.Empty;
            }

            RefreshSelectedSplineJunctionChainCandidates();

            IReadOnlyList<CompatiblePortCandidate> candidates = SplineAnchorUtilities.FindCompatibleConnectBezierTargets(project, spline);
            foreach (CompatiblePortCandidate candidate in candidates)
            {
                CompatibleConnectTargets.Add(candidate);
            }

            HasCompatibleConnectTargets.Value = 0 < CompatibleConnectTargets.Count;
            if (spline.ConnectBezier is not null)
            {
                HasActiveConnectBezier.Value = true;
                PortReferenceModel target = spline.ConnectBezier.TargetPort;
                string portSuffix = string.IsNullOrEmpty(target.PortKey) ? target.Kind.ToString() : target.PortKey;
                ConnectStatusText.Value = $"補間・接続先: {target.ElementId}.{portSuffix} (ハンドル倍率={spline.ConnectBezier.HandleScale:0.##})";
                ConnectHandleScale.Value = (decimal)spline.ConnectBezier.HandleScale;
                ConnectOutputAnchorId.Value = spline.ConnectBezier.OutputAnchorId ?? string.Empty;
                SelectedConnectTarget.Value = CompatibleConnectTargets.FirstOrDefault(c => c.PortRef == target);
            }
            else
            {
                HasActiveConnectBezier.Value = false;
                ConnectStatusText.Value = "未接続";
                ConnectHandleScale.Value = 0.5m;
                ConnectOutputAnchorId.Value = string.Empty;
                SelectedConnectTarget.Value = 0 < CompatibleConnectTargets.Count ? CompatibleConnectTargets[0] : null;
            }
        }
        finally
        {
            IsSyncingSpline = prevSync;
        }
    }

    private void RefreshSelectedSplineJunctionChainCandidates()
    {
        bool prevSync = IsSyncingSpline;
        IsSyncingSpline = true;
        try
        {
            WorldProject? project = Workspace.CurrentProject.Value;
            SplinePlacementNode? spline = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
            string jtKey = SelectedChainJunctionTemplateKey.Value;
            if (project is null || spline is null || string.IsNullOrWhiteSpace(jtKey))
            {
                CompatibleChainJunctionPorts.Clear();
                SelectedChainJunctionPortKey.Value = string.Empty;
                CanExtendJunctionFromSplineOutlet.Value = false;
                return;
            }

            IReadOnlyList<string> compatiblePorts = JunctionAnchorUtilities.FindCompatibleJunctionPortsForSplineOutlet(
                project,
                spline,
                jtKey);
            ObservableCollectionSync.SyncStrings(CompatibleChainJunctionPorts, compatiblePorts.ToList());
            if (!CompatibleChainJunctionPorts.Contains(SelectedChainJunctionPortKey.Value))
            {
                SelectedChainJunctionPortKey.Value = 0 < CompatibleChainJunctionPorts.Count
                    ? CompatibleChainJunctionPorts[0]
                    : string.Empty;
            }

            bool outgoingOccupied = NetworkPortOccupancyUtilities.IsSplineOutletOccupied(project.Placement, spline.Id);
            CanExtendJunctionFromSplineOutlet.Value = !outgoingOccupied
                && !string.IsNullOrEmpty(SelectedChainJunctionPortKey.Value);
        }
        finally
        {
            IsSyncingSpline = prevSync;
        }
    }

    private void ExtendJunctionFromSelectedSplineOutlet()
    {
        string? splineId = Workspace.SelectedSplineId.Value;
        string tplKey = SelectedChainJunctionTemplateKey.Value;
        string portKey = SelectedChainJunctionPortKey.Value;
        if (string.IsNullOrEmpty(splineId) || string.IsNullOrWhiteSpace(tplKey) || string.IsNullOrWhiteSpace(portKey))
        {
            return;
        }

        Workspace.AddChainedJunctionFromSplineOutlet(splineId, tplKey, portKey);
    }

    private void CommitSplineDisplayName()
    {
        SplinePlacementNode? current = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
        if (current is null)
        {
            return;
        }

        IsCommittingSpline = true;
        try
        {
            Workspace.SetSplineDisplayName(current.Id, SplineDisplayName.Value);
        }
        finally
        {
            IsCommittingSpline = false;
        }
    }

    private void CommitSplineMetadata(string? mergePrefix = null)
    {
        SplinePlacementNode? current = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
        if (current is null)
        {
            return;
        }

        string currentKey = string.IsNullOrEmpty(current.Key) ? current.Id : current.Key;
        string nextKey = SplineKey.Value;
        if (!string.Equals(nextKey, currentKey, StringComparison.Ordinal))
        {
            IsCommittingSpline = true;
            try
            {
                if (!Workspace.RenameSplineKey(current.Id, nextKey))
                {
                    bool prevSync = IsSyncingSpline;
                    IsSyncingSpline = true;
                    try
                    {
                        SplineKey.Value = currentKey;
                    }
                    finally
                    {
                        IsSyncingSpline = prevSync;
                    }

                    return;
                }
            }
            finally
            {
                IsCommittingSpline = false;
            }

            current = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
            if (current is null)
            {
                return;
            }
        }

        if (SplineTemplateKey.Value is null)
        {
            return;
        }

        string? nextTemplateKey = string.IsNullOrWhiteSpace(SplineTemplateKey.Value)
            ? null
            : SplineTemplateKey.Value.Trim();
        string? nextPreBuild = string.IsNullOrWhiteSpace(SplinePreBuildUserCode.Value)
            ? null
            : SplinePreBuildUserCode.Value;
        if (string.Equals(current.TemplateKey, nextTemplateKey, StringComparison.Ordinal)
            && string.Equals(current.PreBuildUserCode, nextPreBuild, StringComparison.Ordinal))
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        draft.TemplateKey = nextTemplateKey;
        draft.PreBuildUserCode = nextPreBuild;

        string? mergeKey = string.IsNullOrEmpty(mergePrefix) ? null : $"{mergePrefix}.{current.Id}";
        IsCommittingSpline = true;
        try
        {
            Workspace.ReplaceSplineSnapshot(current.Id, draft, $"スプライン '{current.Id}' の属性を変更", mergeKey);
        }
        finally
        {
            IsCommittingSpline = false;
        }
    }

    private void CommitSelectedSplinePose()
    {
        SplinePlacementNode? current = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
        if (current is null || current.Origin.Kind != SplineOriginKind.ChunkPose)
        {
            return;
        }

        ChunkIndexModel chunk = new((int)(SplineChunkX.Value ?? 0m), (int)(SplineChunkZ.Value ?? 0m));
        PoseDegreesModel localPose = new(
            (double)(SplineLocalX.Value ?? 0m),
            (double)(SplineLocalY.Value ?? 0m),
            (double)(SplineLocalZ.Value ?? 0m),
            (double)(SplineRotX.Value ?? 0m),
            (double)(SplineRotY.Value ?? 0m),
            (double)(SplineRotZ.Value ?? 0m));

        Workspace.SetSplineOriginPose(current.Id, chunk, localPose, $"Inspector.SplinePose.{current.Id}");
    }

    private void AddNewDefaultSpline()
    {
        SceneElementCreationHelper.PlaceDefaultSpline(Workspace, 0, 0, AvailableSplineTemplateKeys);
    }

    private void ClearSelectedSplineTemplate()
    {
        SplinePlacementNode? current = Workspace.FindSpline(Workspace.SelectedSplineId.Value);
        if (current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        draft.TemplateKey = null;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, $"スプライン '{current.Id}' のテンプレートを解除");
    }

    private void ApplySelectedConnectBezier()
    {
        string? splineId = Workspace.SelectedSplineId.Value;
        CompatiblePortCandidate? candidate = SelectedConnectTarget.Value;
        if (string.IsNullOrEmpty(splineId) || !candidate.HasValue)
        {
            return;
        }

        double scale = double.Clamp((double)(ConnectHandleScale.Value ?? 0.5m), 0.05, 5.0);
        string? anchorId = string.IsNullOrWhiteSpace(ConnectOutputAnchorId.Value)
            ? null
            : ConnectOutputAnchorId.Value.Trim();
        if (!string.IsNullOrEmpty(anchorId))
        {
            SplinePlacementNode? currentSpline = Workspace.FindSpline(splineId);
            string? rejectionMessage = null;
            if (!CSharpIdentifierUtilities.TryValidateAnchorId(anchorId, out string formatError))
            {
                rejectionMessage = formatError;
            }
            else if (currentSpline is not null && SplineDefinesAnchorInSegments(currentSpline, anchorId))
            {
                rejectionMessage = $"同一スプライン内でアンカー '{anchorId}' が重複しています。別の名前を指定してください。";
            }

            if (rejectionMessage is not null)
            {
                ConnectOutputAnchorId.Value = currentSpline?.ConnectBezier?.OutputAnchorId ?? string.Empty;
                Workspace.LastStatusMessage.Value = rejectionMessage;
                return;
            }
        }

        Workspace.SetSplineConnectBezier(
            splineId,
            new SplineConnectBezierModel(candidate.Value.PortRef, scale, anchorId));
    }

    private static bool SplineDefinesAnchorInSegments(SplinePlacementNode node, string candidate)
    {
        for (int i = 0; i < node.Curves.Count; i++)
        {
            if (string.Equals(node.Curves[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < node.Gradients.Count; i++)
        {
            if (string.Equals(node.Gradients[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < node.Cants.Count; i++)
        {
            if (string.Equals(node.Cants[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void ClearSelectedConnectBezier()
    {
        string? splineId = Workspace.SelectedSplineId.Value;
        if (!string.IsNullOrEmpty(splineId))
        {
            Workspace.SetSplineConnectBezier(splineId, null);
        }
    }
}
