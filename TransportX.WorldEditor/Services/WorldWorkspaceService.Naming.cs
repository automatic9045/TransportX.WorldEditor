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
    public string? GetElementDisplayName(string? elementId)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(elementId))
        {
            return null;
        }

        SplinePlacementNode? spline = FindSpline(elementId);
        if (spline is not null)
        {
            return string.IsNullOrWhiteSpace(spline.DisplayName) ? null : spline.DisplayName;
        }

        JunctionPlacementNode? junction = FindJunction(elementId);
        if (junction is not null)
        {
            return string.IsNullOrWhiteSpace(junction.DisplayName) ? null : junction.DisplayName;
        }

        ChunkPropPlacement? prop = FindProp(elementId);
        if (prop is not null)
        {
            return string.IsNullOrWhiteSpace(prop.DisplayName) ? null : prop.DisplayName;
        }

        return null;
    }

    public bool SetSplineDisplayName(string splineId, string? displayName)
    {
        SplinePlacementNode? spline = FindSpline(splineId);
        if (spline is null)
        {
            return false;
        }

        string? before = string.IsNullOrWhiteSpace(spline.DisplayName) ? null : spline.DisplayName;
        return ExecuteDisplayNameChange(
            splineId,
            "スプライン",
            before,
            displayName,
            val =>
            {
                SplinePlacementNode? target = FindSpline(splineId);
                if (target is not null)
                {
                    target.DisplayName = val;
                }
            });
    }

    public bool SetJunctionDisplayName(string junctionId, string? displayName)
    {
        JunctionPlacementNode? junction = FindJunction(junctionId);
        if (junction is null)
        {
            return false;
        }

        string? before = string.IsNullOrWhiteSpace(junction.DisplayName) ? null : junction.DisplayName;
        return ExecuteDisplayNameChange(
            junctionId,
            "ジャンクション",
            before,
            displayName,
            val =>
            {
                JunctionPlacementNode? target = FindJunction(junctionId);
                if (target is not null)
                {
                    target.DisplayName = val;
                }
            });
    }

    public bool SetPropDisplayName(string propId, string? displayName)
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
        string? before = string.IsNullOrWhiteSpace(current.DisplayName) ? null : current.DisplayName;
        return ExecuteDisplayNameChange(
            propId,
            "プロップ",
            before,
            displayName,
            val =>
            {
                int curIdx = FindPropIndex(project, propId);
                if (0 <= curIdx)
                {
                    project.Placement.Props[curIdx] = project.Placement.Props[curIdx] with { DisplayName = val };
                }
            });
    }

    public bool RenameSplineKey(string splineId, string? newKey)
    {
        return RenameElementKeyCore(isSpline: true, splineId, newKey);
    }

    public bool RenameJunctionKey(string junctionId, string? newKey)
    {
        return RenameElementKeyCore(isSpline: false, junctionId, newKey);
    }

    private bool ExecuteDisplayNameChange(
        string elementId,
        string kindLabel,
        string? before,
        string? displayName,
        Action<string?> applyValue)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(elementId))
        {
            return false;
        }

        string? normalized = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();
        if (string.Equals(before, normalized, StringComparison.Ordinal))
        {
            return true;
        }

        WorldFileTarget worldTarget = new(
            WorldFileKind.WorldCsx,
            WorldProject.NormalizeRelativePath(project.Placement.RelativePath));
        Execute(new MergeableValueCommand<string?>(
            $"{kindLabel} '{elementId}' の表示名を変更",
            $"World.DisplayName.{elementId}",
            InvalidationScope.None,
            worldTarget,
            before,
            normalized,
            applyValue));
        return true;
    }

    private bool RenameElementKeyCore(bool isSpline, string currentId, string? requestedKey)
    {
        WorldProject? project = CurrentProject.Value;
        if (project is null || string.IsNullOrWhiteSpace(currentId))
        {
            return false;
        }

        string normalizedWorld = WorldProject.NormalizeRelativePath(project.Placement.RelativePath);
        if (project.IsProtected(normalizedWorld))
        {
            LastStatusMessage.Value = "World.csx が上書き保護されているため、Key を変更できません。";
            return false;
        }

        SplinePlacementNode? targetSpline = isSpline ? FindSpline(currentId) : null;
        JunctionPlacementNode? targetJunction = isSpline ? null : FindJunction(currentId);
        if (isSpline && targetSpline is null)
        {
            return false;
        }

        if (!isSpline && targetJunction is null)
        {
            return false;
        }

        if (!CSharpIdentifierUtilities.TryValidateNodeKey(requestedKey, out string reason))
        {
            LastStatusMessage.Value = reason;
            return false;
        }

        string newKey = requestedKey!;
        string? existingKey = isSpline ? targetSpline!.Key : targetJunction!.Key;
        if (string.Equals(currentId, newKey, StringComparison.Ordinal)
            && string.Equals(existingKey, newKey, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (SplinePlacementNode s in project.Placement.Splines)
        {
            if (ReferenceEquals(s, targetSpline))
            {
                continue;
            }

            if (string.Equals(s.Id, newKey, StringComparison.Ordinal)
                || string.Equals(s.Key, newKey, StringComparison.Ordinal))
            {
                LastStatusMessage.Value = $"Key '{newKey}' は他のスプラインで既に使用されています。";
                return false;
            }
        }

        foreach (JunctionPlacementNode j in project.Placement.Junctions)
        {
            if (ReferenceEquals(j, targetJunction))
            {
                continue;
            }

            if (string.Equals(j.Id, newKey, StringComparison.Ordinal)
                || string.Equals(j.Key, newKey, StringComparison.Ordinal))
            {
                LastStatusMessage.Value = $"Key '{newKey}' は他のジャンクションで既に使用されています。";
                return false;
            }
        }

        string kindLabel = isSpline ? "スプライン" : "ジャンクション";
        WorldFileTarget worldTarget = new(WorldFileKind.WorldCsx, normalizedWorld);
        Execute(new DelegateEditorCommand(
            $"{kindLabel} Key を '{currentId}' から '{newKey}' へ変更",
            InvalidationScope.FullRebuild,
            worldTarget,
            () => ApplyElementKeyRename(project, isSpline, currentId, newKey),
            () => ApplyElementKeyRename(project, isSpline, newKey, currentId)));

        LastStatusMessage.Value = $"{kindLabel} の Key を '{newKey}' に変更しました。";
        return true;
    }

    private void ApplyElementKeyRename(WorldProject project, bool isSpline, string fromId, string toId)
    {
        if (isSpline)
        {
            SplinePlacementNode? target = project.Placement.Splines
                .FirstOrDefault(s => string.Equals(s.Id, fromId, StringComparison.Ordinal));
            if (target is null)
            {
                return;
            }

            target.Id = toId;
            target.Key = toId;
        }
        else
        {
            JunctionPlacementNode? target = project.Placement.Junctions
                .FirstOrDefault(j => string.Equals(j.Id, fromId, StringComparison.Ordinal));
            if (target is null)
            {
                return;
            }

            target.Id = toId;
            target.Key = toId;
        }

        foreach (SplinePlacementNode s in project.Placement.Splines)
        {
            bool matchesOrigin = isSpline
                ? s.Origin.Kind == SplineOriginKind.FromSplineOutlet
                : s.Origin.Kind == SplineOriginKind.FromJunctionPort;
            if (matchesOrigin && string.Equals(s.Origin.SourceNodeId, fromId, StringComparison.Ordinal))
            {
                s.Origin = s.Origin with { SourceNodeId = toId };
            }

            if (s.ConnectBezier is not null)
            {
                PortReferenceModel updatedTarget = UpdatePortReferenceId(s.ConnectBezier.TargetPort, isSpline, fromId, toId);
                if (!ReferenceEquals(updatedTarget, s.ConnectBezier.TargetPort))
                {
                    s.ConnectBezier = s.ConnectBezier with { TargetPort = updatedTarget };
                }
            }
        }

        foreach (JunctionPlacementNode j in project.Placement.Junctions)
        {
            bool matchesOrigin = isSpline
                ? j.Origin.Kind == JunctionOriginKind.FromSplineOutlet
                : j.Origin.Kind == JunctionOriginKind.FromJunctionPort;
            if (matchesOrigin && string.Equals(j.Origin.SourceNodeId, fromId, StringComparison.Ordinal))
            {
                j.Origin = j.Origin with { SourceNodeId = toId };
            }
        }

        for (int i = 0; i < project.Placement.Connections.Count; i++)
        {
            ExplicitPortConnection conn = project.Placement.Connections[i];
            PortReferenceModel nextFrom = UpdatePortReferenceId(conn.From, isSpline, fromId, toId);
            PortReferenceModel nextTo = UpdatePortReferenceId(conn.To, isSpline, fromId, toId);
            if (!ReferenceEquals(nextFrom, conn.From) || !ReferenceEquals(nextTo, conn.To))
            {
                project.Placement.Connections[i] = new ExplicitPortConnection(nextFrom, nextTo);
            }
        }

        bool sidecarTouched = false;
        for (int i = 0; i < project.Sidecar.HiddenNodeIds.Count; i++)
        {
            if (string.Equals(project.Sidecar.HiddenNodeIds[i], fromId, StringComparison.Ordinal))
            {
                project.Sidecar.HiddenNodeIds[i] = toId;
                sidecarTouched = true;
            }
        }

        if (sidecarTouched)
        {
            project.MarkDirty(WorldFileKind.EditorJson, "__Editor.json");
        }

        if (isSpline && string.Equals(SelectedSplineId.Value, fromId, StringComparison.Ordinal))
        {
            SelectedSplineId.Value = toId;
        }

        if (!isSpline && string.Equals(SelectedJunctionId.Value, fromId, StringComparison.Ordinal))
        {
            SelectedJunctionId.Value = toId;
        }

        if (PendingConnectSourcePort.Value is not null)
        {
            PortReferenceModel updatedPending = UpdatePortReferenceId(PendingConnectSourcePort.Value, isSpline, fromId, toId);
            if (!ReferenceEquals(updatedPending, PendingConnectSourcePort.Value))
            {
                PendingConnectSourcePort.Value = updatedPending;
            }
        }
    }

    private static PortReferenceModel UpdatePortReferenceId(PortReferenceModel portRef, bool isSpline, string fromId, string toId)
    {
        bool matchesKind = isSpline
            ? portRef.Kind is PortTargetKind.SplineInlet or PortTargetKind.SplineOutlet
            : portRef.Kind == PortTargetKind.JunctionPort;
        return matchesKind && string.Equals(portRef.ElementId, fromId, StringComparison.Ordinal)
            ? portRef with { ElementId = toId }
            : portRef;
    }

    private static int FindPropIndex(WorldProject project, string propId)
    {
        for (int i = 0; i < project.Placement.Props.Count; i++)
        {
            if (string.Equals(project.Placement.Props[i].Id, propId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static void RemovePropById(WorldProject project, string propId)
    {
        int idx = FindPropIndex(project, propId);
        if (0 <= idx)
        {
            project.Placement.Props.RemoveAt(idx);
        }
    }

    private static int FindSplineIndex(WorldProject project, string splineId)
    {
        for (int i = 0; i < project.Placement.Splines.Count; i++)
        {
            if (string.Equals(project.Placement.Splines[i].Id, splineId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static void RemoveSplineById(WorldProject project, string splineId)
    {
        int idx = FindSplineIndex(project, splineId);
        if (0 <= idx)
        {
            project.Placement.Splines.RemoveAt(idx);
        }
    }

    private static int FindJunctionIndex(WorldProject project, string junctionId)
    {
        for (int i = 0; i < project.Placement.Junctions.Count; i++)
        {
            if (string.Equals(project.Placement.Junctions[i].Id, junctionId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static void RemoveJunctionById(WorldProject project, string junctionId)
    {
        int idx = FindJunctionIndex(project, junctionId);
        if (0 <= idx)
        {
            project.Placement.Junctions.RemoveAt(idx);
        }
    }

    private static string GenerateNextJunctionId(WorldProject project)
    {
        return GenerateNextNodeIdentifier(project, "junction_");
    }

    private string? ResolvePlacementJunctionTemplateKey(string? explicitKey, WorldProject project)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey))
        {
            return explicitKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(PlacementJunctionTemplateKey.Value))
        {
            return PlacementJunctionTemplateKey.Value.Trim();
        }

        string fallback = GetDefaultJunctionTemplateKey(project);
        return string.IsNullOrEmpty(fallback) ? null : fallback;
    }

    private static string GetDefaultJunctionTemplateKey(WorldProject project)
    {
        return project.JunctionTemplates.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? string.Empty;
    }

    private static string GenerateNextSplineId(WorldProject project)
    {
        return GenerateNextNodeIdentifier(project, "spline_");
    }

    private static string GenerateNextNodeIdentifier(WorldProject project, string prefix)
    {
        List<string?> existing = new();
        foreach (SplinePlacementNode s in project.Placement.Splines)
        {
            existing.Add(s.Id);
            existing.Add(s.Key);
        }

        foreach (JunctionPlacementNode j in project.Placement.Junctions)
        {
            existing.Add(j.Id);
            existing.Add(j.Key);
        }

        return UniqueKeyUtilities.GenerateNumberedKey(prefix, existing, startIndex: 1, numberFormat: "000");
    }

    private string? ResolvePlacementTemplateKey(string? explicitKey)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey))
        {
            return explicitKey.Trim();
        }

        if (!string.IsNullOrWhiteSpace(PlacementSplineTemplateKey.Value))
        {
            return PlacementSplineTemplateKey.Value.Trim();
        }

        return null;
    }

    private static string GetDefaultSplineTemplateKey(WorldProject project)
    {
        return project.SplineTemplates.Keys
            .OrderBy(static k => k, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault() ?? string.Empty;
    }

    private static string GenerateNextPropId(WorldProject project)
    {
        return UniqueKeyUtilities.GenerateNumberedKey(
            "prop_",
            project.Placement.Props.Select(static p => p.Id),
            startIndex: 1,
            numberFormat: "000");
    }
}
