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
    private void HookJunctionPoseCommit(BindableReactiveProperty<decimal?> prop)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingJunction)
            {
                CommitSelectedJunctionPose();
            }
        }).AddTo(Disposables);
    }

    private void SyncSelectedJunctionFromModel()
    {
        bool prevSync = IsSyncingJunction;
        IsSyncingJunction = true;
        try
        {
            WorldProject? project = Workspace.CurrentProject.Value;
            JunctionPlacementNode? junction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            if (project is null || junction is null)
            {
                HasSelectedJunction.Value = false;
                JunctionTitleText.Value = "ジャンクション";
                JunctionDisplayName.Value = string.Empty;
                JunctionKey.Value = string.Empty;
                JunctionOriginSummaryText.Value = string.Empty;
                IsJunctionChunkPoseOrigin.Value = false;
                AvailableJunctionPortKeys.Clear();
                CompatibleSplineTemplatesForJunctionPort.Clear();
                CompatibleJunctionPortsForJunctionChain.Clear();
                CompatibleExplicitConnectTargets.Clear();
                JunctionPathKeys.Clear();
                JunctionCurveKeys.Clear();
                JunctionCurveExtrusions.Clear();
                JunctionStaticProps.Clear();
                CanExtendSplineFromJunctionPort.Value = false;
                CanExtendJunctionFromJunctionPort.Value = false;
                HasCompatibleExplicitConnectTargets.Value = false;
                SelectedJunctionPortStatusText.Value = "状態: 未選択";
                HasActiveExplicitConnectionOnSelectedPort.Value = false;
                UpdateHasAnySelection();
                return;
            }

            if (!string.IsNullOrWhiteSpace(junction.TemplateKey) && !AvailableJunctionTemplateKeys.Contains(junction.TemplateKey))
            {
                AvailableJunctionTemplateKeys.Add(junction.TemplateKey);
            }

            HasSelectedJunction.Value = true;
            UpdateHasAnySelection();
            string? junctionDisplayName = Workspace.GetElementDisplayName(junction.Id);
            JunctionTitleText.Value = string.IsNullOrEmpty(junctionDisplayName)
                ? "ジャンクション"
                : $"{junctionDisplayName}（ジャンクション）";
            if (!IsCommittingJunction)
            {
                JunctionDisplayName.Value = junctionDisplayName ?? string.Empty;
                JunctionKey.Value = string.IsNullOrEmpty(junction.Key) ? junction.Id : junction.Key;
                JunctionTemplateKey.Value = junction.TemplateKey;
                JunctionPreBuildUserCode.Value = junction.PreBuildUserCode ?? string.Empty;
            }

            JunctionOriginSummaryText.Value = junction.Origin.Kind switch
            {
                JunctionOriginKind.ChunkPose => $"独立配置 (チャンク {junction.Origin.Chunk.X}, {junction.Origin.Chunk.Z})",
                JunctionOriginKind.FromSplineOutlet => $"延長元: スプライン '{junction.Origin.SourceNodeId}' 終端 -> 端子 '{junction.Origin.TargetPortKey}'",
                JunctionOriginKind.FromJunctionPort => $"延長元: ジャンクション '{junction.Origin.SourceNodeId}.{junction.Origin.SourcePortKey}' -> 端子 '{junction.Origin.TargetPortKey}'",
                _ => junction.Origin.Kind.ToString(),
            };

            IsJunctionChunkPoseOrigin.Value = junction.Origin.Kind == JunctionOriginKind.ChunkPose;
            JunctionChunkX.Value = junction.Origin.Chunk.X;
            JunctionChunkZ.Value = junction.Origin.Chunk.Z;
            JunctionLocalX.Value = (decimal)double.Round(junction.Origin.Pose.X, 3);
            JunctionLocalY.Value = (decimal)double.Round(junction.Origin.Pose.Y, 3);
            JunctionLocalZ.Value = (decimal)double.Round(junction.Origin.Pose.Z, 3);
            JunctionRotX.Value = (decimal)double.Round(junction.Origin.Pose.RotationX, 3);
            JunctionRotY.Value = (decimal)double.Round(junction.Origin.Pose.RotationY, 3);
            JunctionRotZ.Value = (decimal)double.Round(junction.Origin.Pose.RotationZ, 3);

            project.JunctionTemplates.TryGetValue(junction.TemplateKey, out JunctionTemplateDocument? templateDoc);

            List<string> portKeys = templateDoc is not null
                ? templateDoc.Ports.Select(p => p.Key).ToList()
                : new List<string>();
            ObservableCollectionSync.SyncStrings(AvailableJunctionPortKeys, portKeys, deferOnUiThread: IsCommittingJunction);
            if (!AvailableJunctionPortKeys.Contains(SelectedJunctionPortKey.Value))
            {
                SelectedJunctionPortKey.Value = 0 < AvailableJunctionPortKeys.Count ? AvailableJunctionPortKeys[0] : string.Empty;
            }

            if (string.IsNullOrWhiteSpace(SelectedJunctionChainTargetTemplateKey.Value)
                || !AvailableJunctionTemplateKeys.Contains(SelectedJunctionChainTargetTemplateKey.Value))
            {
                SelectedJunctionChainTargetTemplateKey.Value = 0 < AvailableJunctionTemplateKeys.Count
                    ? AvailableJunctionTemplateKeys[0]
                    : string.Empty;
            }

            RefreshSelectedJunctionPortTargets();

            List<string> pathKeys = templateDoc is not null
                ? templateDoc.Paths.Select(p => p.Key).ToList()
                : new List<string>();
            ObservableCollectionSync.SyncStrings(JunctionPathKeys, pathKeys, deferOnUiThread: IsCommittingJunction);
            if (!JunctionPathKeys.Contains(SelectedJunctionPathKey.Value))
            {
                SelectedJunctionPathKey.Value = 0 < JunctionPathKeys.Count ? JunctionPathKeys[0] : string.Empty;
            }

            SyncSelectedJunctionPathOverride();

            List<string> curveKeys = templateDoc is not null
                ? templateDoc.Curves.Select(c => c.Key).ToList()
                : new List<string>();
            ObservableCollectionSync.SyncStrings(JunctionCurveKeys, curveKeys, deferOnUiThread: IsCommittingJunction);
            if (!JunctionCurveKeys.Contains(SelectedJunctionCurveKey.Value))
            {
                SelectedJunctionCurveKey.Value = 0 < JunctionCurveKeys.Count ? JunctionCurveKeys[0] : string.Empty;
            }

            SyncSelectedJunctionCurveOverride();

            JunctionStaticProps.Clear();
            for (int i = 0; i < junction.Props.Count; i++)
            {
                JunctionStaticPropPlacement sp = junction.Props[i];
                JunctionStaticProps.Add(new InspectorListEntry(
                    i,
                    $"[{i}] {sp.ModelKey} @ ({sp.Pose.X:0.##}, {sp.Pose.Y:0.##}, {sp.Pose.Z:0.##})"));
            }

            if (SelectedJunctionStaticPropIndex.Value < 0 || JunctionStaticProps.Count <= SelectedJunctionStaticPropIndex.Value)
            {
                SelectedJunctionStaticPropIndex.Value = 0 < JunctionStaticProps.Count ? 0 : -1;
            }
        }
        finally
        {
            IsSyncingJunction = prevSync;
        }
    }

    private void RefreshSelectedJunctionPortTargets()
    {
        bool prevSync = IsSyncingJunction;
        IsSyncingJunction = true;
        try
        {
            CompatibleExplicitConnectTargets.Clear();
            WorldProject? project = Workspace.CurrentProject.Value;
            JunctionPlacementNode? junction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            string portKey = SelectedJunctionPortKey.Value;
            if (project is null || junction is null || string.IsNullOrWhiteSpace(portKey))
            {
                CompatibleSplineTemplatesForJunctionPort.Clear();
                SelectedChainSplineTemplateKey.Value = string.Empty;
                CanExtendSplineFromJunctionPort.Value = false;
                CompatibleJunctionPortsForJunctionChain.Clear();
                SelectedJunctionChainTargetPortKey.Value = string.Empty;
                CanExtendJunctionFromJunctionPort.Value = false;
                SelectedExplicitConnectTarget.Value = null;
                HasCompatibleExplicitConnectTargets.Value = false;
                SelectedJunctionPortStatusText.Value = "状態: 進路端子未選択";
                HasActiveExplicitConnectionOnSelectedPort.Value = false;
                IsSelectedJunctionPortFree.Value = false;
                return;
            }

            PortReferenceModel sourceRef = new(junction.Id, PortTargetKind.JunctionPort, portKey);
            int explicitConnIdx = JunctionAnchorUtilities.FindExplicitConnectionIndexForPort(project.Placement, sourceRef);
            if (0 <= explicitConnIdx)
            {
                ExplicitPortConnection conn = project.Placement.Connections[explicitConnIdx];
                PortReferenceModel other = conn.From == sourceRef ? conn.To : conn.From;
                string otherPortLabel = string.IsNullOrEmpty(other.PortKey) ? other.Kind.ToString() : other.PortKey;
                SelectedJunctionPortStatusText.Value = $"状態: 強制接続済み -> {other.ElementId}.{otherPortLabel}";
                HasActiveExplicitConnectionOnSelectedPort.Value = true;
                IsSelectedJunctionPortFree.Value = false;
                SetJunctionConnectionMode(2);
            }
            else if (JunctionAnchorUtilities.IsJunctionPortOccupied(project.Placement, junction.Id, portKey))
            {
                SelectedJunctionPortStatusText.Value = "状態: 他ノードとの延長で使用中";
                HasActiveExplicitConnectionOnSelectedPort.Value = false;
                IsSelectedJunctionPortFree.Value = false;
            }
            else
            {
                SelectedJunctionPortStatusText.Value = "状態: 未接続 (延長または強制接続が可能)";
                HasActiveExplicitConnectionOnSelectedPort.Value = false;
                IsSelectedJunctionPortFree.Value = true;
            }

            IReadOnlyList<string> splineTemplates = JunctionAnchorUtilities.FindCompatibleSplineTemplatesForJunctionPort(
                project,
                junction,
                portKey);
            ObservableCollectionSync.SyncStrings(CompatibleSplineTemplatesForJunctionPort, splineTemplates.ToList());
            if (!CompatibleSplineTemplatesForJunctionPort.Contains(SelectedChainSplineTemplateKey.Value))
            {
                SelectedChainSplineTemplateKey.Value = 0 < CompatibleSplineTemplatesForJunctionPort.Count
                    ? CompatibleSplineTemplatesForJunctionPort[0]
                    : string.Empty;
            }

            CanExtendSplineFromJunctionPort.Value = !string.IsNullOrEmpty(SelectedChainSplineTemplateKey.Value);

            RefreshSelectedJunctionToJunctionTargets();

            IReadOnlyList<CompatiblePortCandidate> explicitTargets = JunctionAnchorUtilities.FindCompatibleExplicitConnectTargets(
                project,
                sourceRef);
            foreach (CompatiblePortCandidate cand in explicitTargets)
            {
                CompatibleExplicitConnectTargets.Add(cand);
            }

            HasCompatibleExplicitConnectTargets.Value = 0 < CompatibleExplicitConnectTargets.Count;
            SelectedExplicitConnectTarget.Value = 0 < CompatibleExplicitConnectTargets.Count
                ? CompatibleExplicitConnectTargets[0]
                : null;
        }
        finally
        {
            IsSyncingJunction = prevSync;
        }
    }

    private void RefreshSelectedJunctionToJunctionTargets()
    {
        bool prevSync = IsSyncingJunction;
        IsSyncingJunction = true;
        try
        {
            WorldProject? project = Workspace.CurrentProject.Value;
            JunctionPlacementNode? junction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            string srcPort = SelectedJunctionPortKey.Value;
            string dstTpl = SelectedJunctionChainTargetTemplateKey.Value;
            if (project is null || junction is null || string.IsNullOrWhiteSpace(srcPort) || string.IsNullOrWhiteSpace(dstTpl))
            {
                CompatibleJunctionPortsForJunctionChain.Clear();
                SelectedJunctionChainTargetPortKey.Value = string.Empty;
                CanExtendJunctionFromJunctionPort.Value = false;
                return;
            }

            IReadOnlyList<string> targetPorts = JunctionAnchorUtilities.FindCompatibleJunctionPortsForJunctionPort(
                project,
                junction,
                srcPort,
                dstTpl);
            ObservableCollectionSync.SyncStrings(CompatibleJunctionPortsForJunctionChain, targetPorts.ToList());
            if (!CompatibleJunctionPortsForJunctionChain.Contains(SelectedJunctionChainTargetPortKey.Value))
            {
                SelectedJunctionChainTargetPortKey.Value = 0 < CompatibleJunctionPortsForJunctionChain.Count
                    ? CompatibleJunctionPortsForJunctionChain[0]
                    : string.Empty;
            }

            CanExtendJunctionFromJunctionPort.Value = !string.IsNullOrEmpty(SelectedJunctionChainTargetPortKey.Value);
        }
        finally
        {
            IsSyncingJunction = prevSync;
        }
    }

    private void SyncSelectedJunctionPathOverride()
    {
        bool prevSync = IsSyncingJunction;
        IsSyncingJunction = true;
        try
        {
            JunctionPlacementNode? junction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            string pathKey = SelectedJunctionPathKey.Value;
            if (junction is null || string.IsNullOrWhiteSpace(pathKey))
            {
                JunctionPathTrafficDensity.Value = 1.0m;
                JunctionPathOverrideStatusText.Value = "パス未選択";
                return;
            }

            JunctionPathOverrideModel? ov = junction.PathOverrides.FirstOrDefault(
                p => string.Equals(p.PathKey, pathKey, StringComparison.Ordinal));
            if (ov is not null && ov.TrafficDensityFactor.HasValue)
            {
                JunctionPathTrafficDensity.Value = (decimal)double.Round(ov.TrafficDensityFactor.Value, 3);
                JunctionPathOverrideStatusText.Value = $"上書き中: TrafficDensityFactor = {ov.TrafficDensityFactor.Value:0.###}";
            }
            else
            {
                JunctionPathTrafficDensity.Value = 1.0m;
                JunctionPathOverrideStatusText.Value = "未上書き (テンプレート既定値)";
            }
        }
        finally
        {
            IsSyncingJunction = prevSync;
        }
    }

    private void SyncSelectedJunctionCurveOverride()
    {
        bool prevSync = IsSyncingJunction;
        IsSyncingJunction = true;
        try
        {
            JunctionCurveExtrusions.Clear();
            JunctionPlacementNode? junction = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            string curveKey = SelectedJunctionCurveKey.Value;
            if (junction is null || string.IsNullOrWhiteSpace(curveKey))
            {
                SelectedJunctionCurveExtrusionIndex.Value = -1;
                return;
            }

            JunctionCurveOverrideModel? ov = junction.CurveOverrides.FirstOrDefault(
                c => string.Equals(c.CurveKey, curveKey, StringComparison.Ordinal));
            if (ov is not null)
            {
                for (int i = 0; i < ov.Extrusions.Count; i++)
                {
                    CurveExtrusionPlacementRule ext = ov.Extrusions[i];
                    string toStr = ext.To.HasValue ? $"{ext.To.Value.Offset:0.##}m" : "終端";
                    JunctionCurveExtrusions.Add(new InspectorListEntry(
                        i,
                        $"[{i}] {ext.CrossSectionKey} ({ext.From.Offset:0.##}m .. {toStr})"));
                }
            }

            SelectedJunctionCurveExtrusionIndex.Value = 0 < JunctionCurveExtrusions.Count ? 0 : -1;
        }
        finally
        {
            IsSyncingJunction = prevSync;
        }
    }

    private void CommitJunctionDisplayName()
    {
        JunctionPlacementNode? current = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
        if (current is null)
        {
            return;
        }

        IsCommittingJunction = true;
        try
        {
            Workspace.SetJunctionDisplayName(current.Id, JunctionDisplayName.Value);
        }
        finally
        {
            IsCommittingJunction = false;
        }
    }

    private void CommitJunctionMetadata(string? mergePrefix = null)
    {
        JunctionPlacementNode? current = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
        if (current is null)
        {
            return;
        }

        string currentKey = string.IsNullOrEmpty(current.Key) ? current.Id : current.Key;
        string nextKey = JunctionKey.Value;
        if (!string.Equals(nextKey, currentKey, StringComparison.Ordinal))
        {
            IsCommittingJunction = true;
            try
            {
                if (!Workspace.RenameJunctionKey(current.Id, nextKey))
                {
                    bool prevSync = IsSyncingJunction;
                    IsSyncingJunction = true;
                    try
                    {
                        JunctionKey.Value = currentKey;
                    }
                    finally
                    {
                        IsSyncingJunction = prevSync;
                    }

                    return;
                }
            }
            finally
            {
                IsCommittingJunction = false;
            }

            current = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
            if (current is null)
            {
                return;
            }
        }

        string nextTemplateKey = string.IsNullOrWhiteSpace(JunctionTemplateKey.Value)
            ? current.TemplateKey
            : JunctionTemplateKey.Value.Trim();
        string? nextPreBuild = string.IsNullOrWhiteSpace(JunctionPreBuildUserCode.Value)
            ? null
            : JunctionPreBuildUserCode.Value;
        if (string.Equals(current.TemplateKey, nextTemplateKey, StringComparison.Ordinal)
            && string.Equals(current.PreBuildUserCode, nextPreBuild, StringComparison.Ordinal))
        {
            return;
        }

        JunctionPlacementNode draft = JunctionAnchorUtilities.DeepCloneJunctionPlacement(current);
        draft.TemplateKey = nextTemplateKey;
        draft.PreBuildUserCode = nextPreBuild;

        string? mergeKey = string.IsNullOrEmpty(mergePrefix) ? null : $"{mergePrefix}.{current.Id}";
        IsCommittingJunction = true;
        try
        {
            Workspace.ReplaceJunctionSnapshot(current.Id, draft, $"ジャンクション '{current.Id}' の属性を変更", mergeKey);
        }
        finally
        {
            IsCommittingJunction = false;
        }
    }

    private void CommitSelectedJunctionPose()
    {
        JunctionPlacementNode? current = Workspace.FindJunction(Workspace.SelectedJunctionId.Value);
        if (current is null || current.Origin.Kind != JunctionOriginKind.ChunkPose)
        {
            return;
        }

        ChunkIndexModel chunk = new((int)(JunctionChunkX.Value ?? 0m), (int)(JunctionChunkZ.Value ?? 0m));
        PoseDegreesModel localPose = new(
            (double)(JunctionLocalX.Value ?? 0m),
            (double)(JunctionLocalY.Value ?? 0m),
            (double)(JunctionLocalZ.Value ?? 0m),
            (double)(JunctionRotX.Value ?? 0m),
            (double)(JunctionRotY.Value ?? 0m),
            (double)(JunctionRotZ.Value ?? 0m));

        Workspace.SetJunctionOriginPose(current.Id, chunk, localPose, $"Inspector.JunctionPose.{current.Id}");
    }

    private void AddNewDefaultJunction()
    {
        SceneElementCreationHelper.PlaceDefaultJunction(
            Workspace,
            0,
            0,
            AvailableJunctionTemplateKeys,
            requireExplicitTemplate: false);
    }

    private void ExtendSplineFromSelectedJunctionPort()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string portKey = SelectedJunctionPortKey.Value;
        string tplKey = SelectedChainSplineTemplateKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(portKey) || string.IsNullOrWhiteSpace(tplKey))
        {
            return;
        }

        Workspace.AddChainedSplineFromJunctionPort(junctionId, portKey, tplKey);
    }

    private void ExtendJunctionFromSelectedJunctionPort()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string srcPort = SelectedJunctionPortKey.Value;
        string dstTpl = SelectedJunctionChainTargetTemplateKey.Value;
        string dstPort = SelectedJunctionChainTargetPortKey.Value;
        if (string.IsNullOrEmpty(junctionId)
            || string.IsNullOrWhiteSpace(srcPort)
            || string.IsNullOrWhiteSpace(dstTpl)
            || string.IsNullOrWhiteSpace(dstPort))
        {
            return;
        }

        Workspace.AddChainedJunctionFromJunctionPort(junctionId, srcPort, dstTpl, dstPort);
    }

    private void AddExplicitPortConnectionFromSelectedJunction()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string portKey = SelectedJunctionPortKey.Value;
        CompatiblePortCandidate? target = SelectedExplicitConnectTarget.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(portKey) || !target.HasValue)
        {
            return;
        }

        Workspace.AddExplicitPortConnection(
            new PortReferenceModel(junctionId, PortTargetKind.JunctionPort, portKey),
            target.Value.PortRef);
    }

    private void DisconnectExplicitConnectionOnSelectedJunctionPort()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string portKey = SelectedJunctionPortKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(portKey))
        {
            return;
        }

        Workspace.RemoveExplicitPortConnectionForPort(new PortReferenceModel(junctionId, PortTargetKind.JunctionPort, portKey));
    }

    private void SetJunctionConnectionMode(int mode)
    {
        IsJunctionExtendSplineMode.Value = mode == 0;
        IsJunctionChainJunctionMode.Value = mode == 1;
        IsJunctionExplicitConnectMode.Value = mode == 2;
    }

    private void SyncPortPickToggleStates()
    {
        bool isConnect = Workspace.ActiveToolMode.Value == EditorToolMode.ConnectPort;
        PortReferenceModel? pending = Workspace.PendingConnectSourcePort.Value;

        string? selectedSpline = Workspace.SelectedSplineId.Value;
        IsPickingSplineConnectTargetIn3D.Value = isConnect
            && pending is not null
            && pending.Kind == PortTargetKind.SplineOutlet
            && !string.IsNullOrEmpty(selectedSpline)
            && string.Equals(pending.ElementId, selectedSpline, StringComparison.Ordinal);

        string? selectedJunction = Workspace.SelectedJunctionId.Value;
        string selectedPort = SelectedJunctionPortKey.Value;
        IsPickingJunctionConnectTargetIn3D.Value = isConnect
            && pending is not null
            && pending.Kind == PortTargetKind.JunctionPort
            && !string.IsNullOrEmpty(selectedJunction)
            && !string.IsNullOrEmpty(selectedPort)
            && string.Equals(pending.ElementId, selectedJunction, StringComparison.Ordinal)
            && string.Equals(pending.PortKey, selectedPort, StringComparison.Ordinal);
    }

    private void ToggleSplineConnectPickIn3D()
    {
        string? splineId = Workspace.SelectedSplineId.Value;
        if (string.IsNullOrEmpty(splineId))
        {
            return;
        }

        PortReferenceModel sourceRef = new(splineId, PortTargetKind.SplineOutlet, null);
        if (IsPickingSplineConnectTargetIn3D.Value)
        {
            Workspace.PendingConnectSourcePort.Value = null;
            Workspace.ActiveToolMode.Value = EditorToolMode.Select;
            return;
        }

        Workspace.PendingConnectSourcePort.Value = sourceRef;
        Workspace.ActiveToolMode.Value = EditorToolMode.ConnectPort;
        Workspace.LastStatusMessage.Value = $"接続先ポートを 3D ビューでクリックしてください ({splineId}.Outlet / Escで解除)。";
        Workspace.RequestActivateViewport();
    }

    private void ToggleJunctionConnectPickIn3D()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string portKey = SelectedJunctionPortKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(portKey))
        {
            return;
        }

        if (IsPickingJunctionConnectTargetIn3D.Value)
        {
            Workspace.PendingConnectSourcePort.Value = null;
            Workspace.ActiveToolMode.Value = EditorToolMode.Select;
            return;
        }

        if (!IsSelectedJunctionPortFree.Value)
        {
            Workspace.LastStatusMessage.Value = $"ポート '{junctionId}.{portKey}' はすでに接続されています。先に接続を解除してください。";
            return;
        }

        PortReferenceModel sourceRef = new(junctionId, PortTargetKind.JunctionPort, portKey);
        Workspace.PendingConnectSourcePort.Value = sourceRef;
        Workspace.ActiveToolMode.Value = EditorToolMode.ConnectPort;
        Workspace.LastStatusMessage.Value = $"接続先ポートを 3D ビューでクリックしてください ({junctionId}.{portKey} / Escで解除)。";
        Workspace.RequestActivateViewport();
    }

    private void ApplySelectedJunctionPathOverride()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string pathKey = SelectedJunctionPathKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(pathKey))
        {
            return;
        }

        double density = double.Clamp((double)(JunctionPathTrafficDensity.Value ?? 1.0m), 0.0, 100.0);
        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' パス '{pathKey}' の TrafficDensityFactor を設定",
            null,
            draft =>
            {
                JunctionPathOverrideModel? existing = draft.PathOverrides.FirstOrDefault(
                    p => string.Equals(p.PathKey, pathKey, StringComparison.Ordinal));
                if (existing is null)
                {
                    existing = new JunctionPathOverrideModel { PathKey = pathKey };
                    draft.PathOverrides.Add(existing);
                }

                existing.TrafficDensityFactor = density;
            });
    }

    private void RemoveSelectedJunctionPathOverride()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string pathKey = SelectedJunctionPathKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(pathKey))
        {
            return;
        }

        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' パス '{pathKey}' の上書きを解除",
            null,
            draft =>
            {
                for (int i = draft.PathOverrides.Count - 1; 0 <= i; i--)
                {
                    if (string.Equals(draft.PathOverrides[i].PathKey, pathKey, StringComparison.Ordinal))
                    {
                        draft.PathOverrides.RemoveAt(i);
                    }
                }
            });
    }

    private void AddSelectedJunctionCurveExtrusion()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string curveKey = SelectedJunctionCurveKey.Value;
        string sectionKey = NewCurveExtrusionSectionKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(curveKey) || string.IsNullOrWhiteSpace(sectionKey))
        {
            return;
        }

        double fromDist = double.Max(0.0, (double)(NewCurveExtrusionFrom.Value ?? 0m));
        double toDist = double.Max(fromDist, (double)(NewCurveExtrusionTo.Value ?? 5m));
        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' 補助曲線 '{curveKey}' に断面押し出しを追加",
            null,
            draft =>
            {
                JunctionCurveOverrideModel? existing = draft.CurveOverrides.FirstOrDefault(
                    c => string.Equals(c.CurveKey, curveKey, StringComparison.Ordinal));
                if (existing is null)
                {
                    existing = new JunctionCurveOverrideModel { CurveKey = curveKey };
                    draft.CurveOverrides.Add(existing);
                }

                existing.Extrusions.Add(new CurveExtrusionPlacementRule
                {
                    CrossSectionKey = sectionKey,
                    From = AnchoredDistance.Absolute(fromDist),
                    To = AnchoredDistance.Absolute(toDist),
                });
            });
    }

    private void RemoveSelectedJunctionCurveExtrusion()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string curveKey = SelectedJunctionCurveKey.Value;
        int idx = SelectedJunctionCurveExtrusionIndex.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(curveKey) || idx < 0)
        {
            return;
        }

        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' 補助曲線 '{curveKey}' の断面押し出しを削除",
            null,
            draft =>
            {
                JunctionCurveOverrideModel? existing = draft.CurveOverrides.FirstOrDefault(
                    c => string.Equals(c.CurveKey, curveKey, StringComparison.Ordinal));
                if (existing is not null && 0 <= idx && idx < existing.Extrusions.Count)
                {
                    existing.Extrusions.RemoveAt(idx);
                    if (existing.Extrusions.Count == 0 && existing.Props.Count == 0)
                    {
                        draft.CurveOverrides.Remove(existing);
                    }
                }
            });
    }

    private void AddSelectedJunctionStaticProp()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        string modelKey = NewJunctionStaticPropModelKey.Value;
        if (string.IsNullOrEmpty(junctionId) || string.IsNullOrWhiteSpace(modelKey))
        {
            return;
        }

        PoseDegreesModel pose = PoseDegreesModel.FromTranslation(
            (double)(NewJunctionStaticPropX.Value ?? 0m),
            (double)(NewJunctionStaticPropY.Value ?? 0m),
            (double)(NewJunctionStaticPropZ.Value ?? 0m));

        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' にプロップ (単発) '{modelKey}' を追加",
            null,
            draft => draft.Props.Add(new JunctionStaticPropPlacement(modelKey.Trim(), pose)));
    }

    private void RemoveSelectedJunctionStaticProp()
    {
        string? junctionId = Workspace.SelectedJunctionId.Value;
        int idx = SelectedJunctionStaticPropIndex.Value;
        if (string.IsNullOrEmpty(junctionId) || idx < 0)
        {
            return;
        }

        Workspace.MutateJunctionPlacement(
            junctionId,
            $"ジャンクション '{junctionId}' のプロップ (単発) を削除",
            null,
            draft =>
            {
                if (0 <= idx && idx < draft.Props.Count)
                {
                    draft.Props.RemoveAt(idx);
                }
            });
    }
}
