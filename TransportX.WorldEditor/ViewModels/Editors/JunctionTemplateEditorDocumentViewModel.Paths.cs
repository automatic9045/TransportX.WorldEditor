using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Network;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Controls;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

public sealed partial class JunctionTemplateEditorDocumentViewModel
{
    private void SyncPathInspector()
    {
        bool prevSync = IsSyncing;
        bool prevUpdate = IsUpdatingLists;
        IsSyncing = true;
        IsUpdatingLists = true;
        try
        {
            int prevSegIdx = SelectedPathSegment.Value?.Index ?? -1;
            int prevWIdx = SelectedPathWidth.Value?.Index ?? -1;

            WorldProject? project = GetProject();
            JunctionTemplateDocument? doc = GetDocument();
            JunctionPathRow? row = SelectedPath.Value;
            if (project is null || doc is null || row is null || row.Index < 0 || doc.Paths.Count <= row.Index)
            {
                HasSelectedPath.Value = false;
                PathSegments.Clear();
                PathWidths.Clear();
                PathRules.Clear();
                ObservableCollectionSync.SyncStrings(AvailablePathAnchorOptions, new List<string> { AbsoluteAnchorOption }, deferOnUiThread: IsCommitting);
                SyncPathSegmentInspector();
                SyncPathWidthInspector();
                return;
            }

            HasSelectedPath.Value = true;
            JunctionPathTemplateModel path = doc.Paths[row.Index];
            PathKey.Value = path.Key;
            PathFromPortKey.Value = path.FromPortKey;
            PathFromPinIndex.Value = path.FromPinIndex;
            PathToPortKey.Value = path.ToPortKey;
            PathToPinIndex.Value = path.ToPinIndex;
            PathTrafficDensityFactor.Value = path.TrafficDensityFactor.HasValue ? (decimal)path.TrafficDensityFactor.Value : null;
            PathAllowedTrafficGroupKey.Value = string.IsNullOrWhiteSpace(path.AllowedTrafficGroupKey) ? null : path.AllowedTrafficGroupKey;

            List<string> anchorOpts = new() { AbsoluteAnchorOption };
            IReadOnlyList<ResolvedAnchorInfo> pathAnchors = JunctionAnchorUtilities.CollectPathAnchors(doc, project.LaneLayouts, path);
            foreach (ResolvedAnchorInfo info in pathAnchors)
            {
                if (!anchorOpts.Contains(info.AnchorId, StringComparer.Ordinal))
                {
                    anchorOpts.Add(info.AnchorId);
                }
            }

            ObservableCollectionSync.SyncStrings(AvailablePathAnchorOptions, anchorOpts, deferOnUiThread: IsCommitting);

            PathSegments.Clear();
            for (int i = 0; i < path.Segments.Count; i++)
            {
                JunctionCurveSegment seg = path.Segments[i];
                string anc = string.IsNullOrEmpty(seg.OutputAnchorId) ? string.Empty : $" out {seg.OutputAnchorId}";
                PathSegments.Add(new JunctionSegmentRow(i, $"#{i}: {seg.Kind} ({seg.TargetPose.X:0.#}, {seg.TargetPose.Z:0.#}){anc}"));
            }

            PathWidths.Clear();
            for (int i = 0; i < path.WidthSegments.Count; i++)
            {
                JunctionWidthSegment ws = path.WidthSegments[i];
                string anc = string.IsNullOrEmpty(ws.OutputAnchorId) ? string.Empty : $" out {ws.OutputAnchorId}";
                PathWidths.Add(new JunctionWidthRow(i, $"#{i}: {ws.Kind} L={ws.LeftWidth:0.##} R={ws.RightWidth:0.##} len={ws.Length}{anc}"));
            }

            SelectedPathSegment.Value = 0 <= prevSegIdx && prevSegIdx < PathSegments.Count ? PathSegments[prevSegIdx] : PathSegments.FirstOrDefault();
            SelectedPathWidth.Value = 0 <= prevWIdx && prevWIdx < PathWidths.Count ? PathWidths[prevWIdx] : PathWidths.FirstOrDefault();

            SyncPathSegmentInspector();
            SyncPathWidthInspector();
            PathRules.SyncFromOwner(path.Props, path.Extrusions);
        }
        finally
        {
            IsUpdatingLists = prevUpdate;
            IsSyncing = prevSync;
        }
    }

    private void SyncPathSegmentInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionPathTemplateModel? path = GetSelectedPathModel();
            JunctionSegmentRow? row = SelectedPathSegment.Value;
            if (path is null || row is null || row.Index < 0 || path.Segments.Count <= row.Index)
            {
                HasSelectedPathSegment.Value = false;
                return;
            }

            HasSelectedPathSegment.Value = true;
            JunctionCurveSegment seg = path.Segments[row.Index];
            bool isToEnd = seg.Kind is JunctionCurveSegmentKind.StraightToEnd or JunctionCurveSegmentKind.BezierToEnd;
            bool isBezier = seg.Kind is JunctionCurveSegmentKind.BezierTo or JunctionCurveSegmentKind.BezierToEnd;
            PathSegKind.Value = seg.Kind;
            PathSegShapeIndex.Value = isBezier ? 1 : 0;
            PathSegHasTargetPose.Value = !isToEnd;
            PathSegIsToEnd.Value = isToEnd;
            PathSegIsBezier.Value = isBezier;
            PathSegX.Value = (decimal)seg.TargetPose.X;
            PathSegY.Value = (decimal)seg.TargetPose.Y;
            PathSegZ.Value = (decimal)seg.TargetPose.Z;
            PathSegRotX.Value = (decimal)seg.TargetPose.RotationX;
            PathSegRotY.Value = (decimal)seg.TargetPose.RotationY;
            PathSegRotZ.Value = (decimal)seg.TargetPose.RotationZ;
            PathSegHandleScale.Value = (decimal)seg.HandleScale;
            PathSegAnchorId.Value = seg.OutputAnchorId ?? string.Empty;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }

    private void SyncPathWidthInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionPathTemplateModel? path = GetSelectedPathModel();
            JunctionWidthRow? row = SelectedPathWidth.Value;
            if (path is null || row is null || row.Index < 0 || path.WidthSegments.Count <= row.Index)
            {
                HasSelectedPathWidth.Value = false;
                return;
            }

            HasSelectedPathWidth.Value = true;
            JunctionWidthSegment ws = path.WidthSegments[row.Index];
            WidthKind.Value = ws.Kind;
            WidthIsTransition.Value = ws.Kind == JunctionWidthSegmentKind.TransitionTo;
            WidthLeft.Value = (decimal)ws.LeftWidth;
            WidthRight.Value = (decimal)ws.RightWidth;
            WidthLengthAnchor.Value = string.IsNullOrEmpty(ws.Length.AnchorId) ? AbsoluteAnchorOption : ws.Length.AnchorId;
            WidthLengthOffset.Value = (decimal)ws.Length.Offset;
            WidthAnchorId.Value = ws.OutputAnchorId ?? string.Empty;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }


    // ---- Paths (Wire) CRUD ----

    private void AddPath()
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null || doc.Ports.Count == 0)
        {
            return;
        }

        string fromPort = doc.Ports[0].Key;
        string toPort = 1 < doc.Ports.Count ? doc.Ports[1].Key : doc.Ports[0].Key;
        string newKey = GenerateUniqueKey("Path", doc.Paths.Select(p => p.Key));

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{newKey}' を追加",
            draft =>
            {
                JunctionPathTemplateModel created = new()
                {
                    Key = newKey,
                    FromPortKey = fromPort,
                    FromPinIndex = 0,
                    ToPortKey = toPort,
                    ToPinIndex = 0,
                };
                created.Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.BezierToEnd, PoseDegreesModel.Identity, 0.5));
                draft.Paths.Add(created);
            });
        SelectPathIndex(Paths.Count - 1);
    }

    public void CancelPendingWireStart()
    {
        PendingWireFromPin.Value = null;
        PathWiringStatusText.Value = "結線モード: 始点ピンをクリックしてください";
    }

    public bool IsPinCompatibleWithPendingStart(string portKey, int pinIndex, int relayIndex = -1)
    {
        if (PendingWireFromPin.Value is not JunctionWirePinSelection pendingStart)
        {
            return false;
        }

        WorldProject? project = GetProject();
        JunctionTemplateDocument? doc = GetDocument();
        if (project is null || doc is null)
        {
            return false;
        }

        return TryResolveWirePair(
            doc,
            project,
            pendingStart,
            portKey,
            pinIndex,
            relayIndex,
            out _,
            out _,
            out _,
            out _);
    }

    public bool HandleWiringPinClick(string portKey, int pinIndex, int relayIndex = -1)
    {
        WorldProject? project = GetProject();
        JunctionTemplateDocument? doc = GetDocument();
        if (project is null || doc is null)
        {
            return false;
        }

        if (PendingWireFromPin.Value is null)
        {
            string resolvedKey = portKey;
            int resolvedPin = pinIndex;
            if (!TryGetPinDirection(doc, project, resolvedKey, resolvedPin, out LaneFlowDirections resolvedDir))
            {
                return false;
            }

            if (0 <= relayIndex && relayIndex < doc.Relays.Count
                && TryNormalizeRelayInputPinIndex(doc, project, portKey, pinIndex, relayIndex, out int inputPin))
            {
                if (TryGetRelayCandidate(doc, project, relayIndex, inputPin, useOutputSide: false, out string inKey, out int inIdx, out LaneFlowDirections inDir)
                    && inDir is LaneFlowDirections.Out or LaneFlowDirections.InOut)
                {
                    resolvedKey = inKey;
                    resolvedPin = inIdx;
                    resolvedDir = inDir;
                }
                else if (TryGetRelayCandidate(doc, project, relayIndex, inputPin, useOutputSide: true, out string outKey, out int outIdx, out LaneFlowDirections outDir)
                    && outDir is LaneFlowDirections.Out or LaneFlowDirections.InOut)
                {
                    resolvedKey = outKey;
                    resolvedPin = outIdx;
                    resolvedDir = outDir;
                }
            }

            PendingWireFromPin.Value = new JunctionWirePinSelection(resolvedKey, resolvedPin, resolvedDir, relayIndex);
            PathWiringStatusText.Value = $"結線モード: 始点 {resolvedKey}[{resolvedPin}] → 終点ピンをクリック";
            return true;
        }

        JunctionWirePinSelection pendingStart = PendingWireFromPin.Value.Value;
        if (IsSamePhysicalPin(doc, project, pendingStart, portKey, pinIndex, relayIndex))
        {
            CancelPendingWireStart();
            return false;
        }

        if (!TryResolveWirePair(
            doc,
            project,
            pendingStart,
            portKey,
            pinIndex,
            relayIndex,
            out string fromPort,
            out int fromPin,
            out string toPort,
            out int toPin))
        {
            Workspace.LastStatusMessage.Value = "始点ピンと終点ピンの進行方向が一致しないため結線できません。";
            return false;
        }

        AddPathBetweenPins(fromPort, fromPin, toPort, toPin);
        CancelPendingWireStart();
        return true;
    }

    internal static bool IsSamePhysicalPin(
        JunctionTemplateDocument doc,
        WorldProject project,
        JunctionWirePinSelection pendingStart,
        string portKey,
        int pinIndex,
        int relayIndex)
    {
        if (0 <= relayIndex && pendingStart.RelayIndex == relayIndex)
        {
            if (TryNormalizeRelayInputPinIndex(doc, project, pendingStart.PortKey, pendingStart.PinIndex, relayIndex, out int startInputPin)
                && TryNormalizeRelayInputPinIndex(doc, project, portKey, pinIndex, relayIndex, out int clickedInputPin))
            {
                return startInputPin == clickedInputPin;
            }
        }

        return string.Equals(pendingStart.PortKey, portKey, StringComparison.Ordinal)
            && pendingStart.PinIndex == pinIndex;
    }

    private void AddPathBetweenPins(string fromPortKey, int fromPinIndex, string toPortKey, int toPinIndex)
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        string newKey = GenerateUniqueKey($"{fromPortKey}_{toPortKey}", doc.Paths.Select(p => p.Key));
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{newKey}' を追加",
            draft =>
            {
                JunctionPathTemplateModel created = new()
                {
                    Key = newKey,
                    FromPortKey = fromPortKey,
                    FromPinIndex = fromPinIndex,
                    ToPortKey = toPortKey,
                    ToPinIndex = toPinIndex,
                };
                created.Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.BezierToEnd, PoseDegreesModel.Identity, 0.5));
                draft.Paths.Add(created);
            });
        SelectPathIndex(Paths.Count - 1);
    }

    private static bool TryResolveWirePair(
        JunctionTemplateDocument doc,
        WorldProject project,
        JunctionWirePinSelection pendingStart,
        string clickedPortKey,
        int clickedPinIndex,
        int clickedRelayIndex,
        out string fromPortKey,
        out int fromPinIndex,
        out string toPortKey,
        out int toPinIndex)
    {
        fromPortKey = string.Empty;
        fromPinIndex = 0;
        toPortKey = string.Empty;
        toPinIndex = 0;

        if (IsSamePhysicalPin(doc, project, pendingStart, clickedPortKey, clickedPinIndex, clickedRelayIndex))
        {
            return false;
        }

        List<(string Key, int Pin, LaneFlowDirections Dir)> fromCandidates = new()
        {
            (pendingStart.PortKey, pendingStart.PinIndex, pendingStart.Directions),
        };
        if (0 <= pendingStart.RelayIndex
            && pendingStart.RelayIndex < doc.Relays.Count
            && TryNormalizeRelayInputPinIndex(doc, project, pendingStart.PortKey, pendingStart.PinIndex, pendingStart.RelayIndex, out int startInputPin))
        {
            bool startIsOutput = string.Equals(pendingStart.PortKey, doc.Relays[pendingStart.RelayIndex].OutputKey, StringComparison.Ordinal);
            if (TryGetRelayCandidate(doc, project, pendingStart.RelayIndex, startInputPin, !startIsOutput, out string altFromKey, out int altFromPin, out LaneFlowDirections altFromDir))
            {
                fromCandidates.Add((altFromKey, altFromPin, altFromDir));
            }
        }

        List<(string Key, int Pin, LaneFlowDirections Dir)> toCandidates = new();
        if (0 <= clickedRelayIndex
            && clickedRelayIndex < doc.Relays.Count
            && TryNormalizeRelayInputPinIndex(doc, project, clickedPortKey, clickedPinIndex, clickedRelayIndex, out int clickedInputPin))
        {
            if (TryGetRelayCandidate(doc, project, clickedRelayIndex, clickedInputPin, useOutputSide: false, out string inKey, out int inPin, out LaneFlowDirections inDir))
            {
                toCandidates.Add((inKey, inPin, inDir));
            }

            if (TryGetRelayCandidate(doc, project, clickedRelayIndex, clickedInputPin, useOutputSide: true, out string outKey, out int outPin, out LaneFlowDirections outDir))
            {
                toCandidates.Add((outKey, outPin, outDir));
            }
        }
        else if (TryGetPinDirection(doc, project, clickedPortKey, clickedPinIndex, out LaneFlowDirections clickedDir))
        {
            toCandidates.Add((clickedPortKey, clickedPinIndex, clickedDir));
        }

        foreach ((string fKey, int fPin, LaneFlowDirections fDir) in fromCandidates)
        {
            LaneFlowDirections expectedToDir = LaneDefinition.ReverseDirection(fDir);
            foreach ((string tKey, int tPin, LaneFlowDirections tDir) in toCandidates)
            {
                if (expectedToDir == tDir)
                {
                    fromPortKey = fKey;
                    fromPinIndex = fPin;
                    toPortKey = tKey;
                    toPinIndex = tPin;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetPinDirection(
        JunctionTemplateDocument doc,
        WorldProject project,
        string portKey,
        int pinIndex,
        out LaneFlowDirections direction)
    {
        if (JunctionAnchorUtilities.TryGetPortDefinition(doc, project.LaneLayouts, portKey, out LaneLayoutDocument? layout, out _)
            && layout is not null
            && 0 <= pinIndex
            && pinIndex < layout.Lanes.Count)
        {
            direction = layout.Lanes[pinIndex].Directions;
            return true;
        }

        direction = default;
        return false;
    }

    private static bool TryNormalizeRelayInputPinIndex(
        JunctionTemplateDocument doc,
        WorldProject project,
        string portKey,
        int pinIndex,
        int relayIndex,
        out int inputSidePinIndex)
    {
        inputSidePinIndex = -1;
        if (relayIndex < 0 || doc.Relays.Count <= relayIndex)
        {
            return false;
        }

        JunctionRelayDefinition relay = doc.Relays[relayIndex];
        if (!project.LaneLayouts.TryGetValue(relay.LayoutKey, out LaneLayoutDocument? baseLayout))
        {
            return false;
        }

        if (string.Equals(portKey, relay.InputKey, StringComparison.Ordinal))
        {
            if (0 <= pinIndex && pinIndex < baseLayout.Lanes.Count)
            {
                inputSidePinIndex = pinIndex;
                return true;
            }

            return false;
        }

        if (string.Equals(portKey, relay.OutputKey, StringComparison.Ordinal))
        {
            int flipped = baseLayout.Lanes.Count - 1 - pinIndex;
            if (0 <= flipped && flipped < baseLayout.Lanes.Count)
            {
                inputSidePinIndex = flipped;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetRelayCandidate(
        JunctionTemplateDocument doc,
        WorldProject project,
        int relayIndex,
        int inputSidePinIndex,
        bool useOutputSide,
        out string key,
        out int pinIndex,
        out LaneFlowDirections direction)
    {
        key = string.Empty;
        pinIndex = 0;
        direction = default;

        if (relayIndex < 0 || doc.Relays.Count <= relayIndex)
        {
            return false;
        }

        JunctionRelayDefinition relay = doc.Relays[relayIndex];
        if (!project.LaneLayouts.TryGetValue(relay.LayoutKey, out LaneLayoutDocument? baseLayout)
            || inputSidePinIndex < 0
            || baseLayout.Lanes.Count <= inputSidePinIndex)
        {
            return false;
        }

        if (!useOutputSide)
        {
            key = relay.InputKey;
            pinIndex = inputSidePinIndex;
            direction = baseLayout.Lanes[inputSidePinIndex].Directions;
            return true;
        }

        key = relay.OutputKey;
        pinIndex = baseLayout.Lanes.Count - 1 - inputSidePinIndex;
        direction = LaneDefinition.ReverseDirection(baseLayout.Lanes[inputSidePinIndex].Directions);
        return true;
    }

    private void RemoveSelectedPath()
    {
        JunctionPathRow? row = SelectedPath.Value;
        if (row is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{row.Key}' を削除",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Paths.Count)
                {
                    draft.Paths.RemoveAt(row.Index);
                }
            });
    }

    private void CommitSelectedPathMeta()
    {
        JunctionPathRow? row = SelectedPath.Value;
        if (row is null || PathFromPortKey.Value is null || PathToPortKey.Value is null)
        {
            return;
        }

        string key = (PathKey.Value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        double? td = PathTrafficDensityFactor.Value.HasValue ? (double)PathTrafficDensityFactor.Value.Value : null;
        string? allowedTraffic = string.IsNullOrWhiteSpace(PathAllowedTrafficGroupKey.Value)
            ? null
            : PathAllowedTrafficGroupKey.Value.Trim();
        string fromPortKey = PathFromPortKey.Value.Trim();
        string toPortKey = PathToPortKey.Value.Trim();
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{key}' を編集",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Paths.Count)
                {
                    JunctionPathTemplateModel p = draft.Paths[row.Index];
                    p.Key = key;
                    p.FromPortKey = fromPortKey;
                    p.FromPinIndex = int.Max(0, (int)(PathFromPinIndex.Value ?? 0m));
                    p.ToPortKey = toPortKey;
                    p.ToPinIndex = int.Max(0, (int)(PathToPinIndex.Value ?? 0m));
                    p.TrafficDensityFactor = td;
                    p.AllowedTrafficGroupKey = allowedTraffic;
                }
            },
            $"JunctionTemplate.{TemplateKey}.PathMeta.{row.Index}");
    }

    private void AddPathSegment()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        if (pRow is null)
        {
            return;
        }

        int insertedIndex = -1;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' にセグメントを追加",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count)
                {
                    List<JunctionCurveSegment> segs = draft.Paths[pRow.Index].Segments;
                    if (segs.Count == 0)
                    {
                        segs.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.BezierToEnd, PoseDegreesModel.Identity, 0.5));
                        insertedIndex = 0;
                    }
                    else if (segs[^1].Kind is JunctionCurveSegmentKind.StraightToEnd or JunctionCurveSegmentKind.BezierToEnd)
                    {
                        insertedIndex = segs.Count - 1;
                        segs.Insert(insertedIndex, new JunctionCurveSegment(JunctionCurveSegmentKind.BezierTo, PoseDegreesModel.Identity, 0.5));
                    }
                    else
                    {
                        segs.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.BezierToEnd, PoseDegreesModel.Identity, 0.5));
                        insertedIndex = segs.Count - 1;
                    }
                }
            });
        if (0 <= insertedIndex && insertedIndex < PathSegments.Count)
        {
            SelectedPathSegment.Value = PathSegments[insertedIndex];
        }
        else
        {
            SelectedPathSegment.Value = PathSegments.LastOrDefault();
        }
    }

    private void RemoveSelectedPathSegment()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionSegmentRow? sRow = SelectedPathSegment.Value;
        WorldProject? project = GetProject();
        JunctionTemplateDocument? doc = GetDocument();
        if (pRow is null || sRow is null || project is null || doc is null)
        {
            return;
        }

        string? removedAnchor = 0 <= pRow.Index && pRow.Index < doc.Paths.Count && 0 <= sRow.Index && sRow.Index < doc.Paths[pRow.Index].Segments.Count
            ? doc.Paths[pRow.Index].Segments[sRow.Index].OutputAnchorId
            : null;
        double? resolvedS = ResolveAnchorS(doc, project, pRow.Index, isPath: true, removedAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' のセグメントを削除",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count)
                {
                    JunctionPathTemplateModel p = draft.Paths[pRow.Index];
                    if (0 <= sRow.Index && sRow.Index < p.Segments.Count)
                    {
                        p.Segments.RemoveAt(sRow.Index);
                        if (!string.IsNullOrEmpty(removedAnchor) && resolvedS.HasValue)
                        {
                            JunctionAnchorUtilities.ExpandPathAnchorReferencesToAbsolute(p, removedAnchor, resolvedS.Value);
                        }
                    }
                }
            });
    }

    private void CommitSelectedPathSegmentShape()
    {
        bool isToEnd = PathSegIsToEnd.Value;
        bool isBezier = PathSegShapeIndex.Value != 0;
        JunctionCurveSegmentKind nextKind = (isToEnd, isBezier) switch
        {
            (true, true) => JunctionCurveSegmentKind.BezierToEnd,
            (true, false) => JunctionCurveSegmentKind.StraightToEnd,
            (false, true) => JunctionCurveSegmentKind.BezierTo,
            (false, false) => JunctionCurveSegmentKind.StraightTo,
        };

        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            PathSegKind.Value = nextKind;
        }
        finally
        {
            IsSyncing = prevSync;
        }

        CommitSelectedPathSegment();
    }

    private void CommitSelectedPathSegment()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionSegmentRow? sRow = SelectedPathSegment.Value;
        if (pRow is null || sRow is null)
        {
            return;
        }

        JunctionCurveSegmentKind kind = PathSegKind.Value;
        bool isToEnd = kind is JunctionCurveSegmentKind.StraightToEnd or JunctionCurveSegmentKind.BezierToEnd;
        bool isBezier = kind is JunctionCurveSegmentKind.BezierTo or JunctionCurveSegmentKind.BezierToEnd;
        PathSegHasTargetPose.Value = !isToEnd;
        PathSegIsToEnd.Value = isToEnd;
        PathSegIsBezier.Value = isBezier;

        JunctionTemplateDocument? doc = GetDocument();
        string? oldAnchor = doc is not null && 0 <= pRow.Index && pRow.Index < doc.Paths.Count
            && 0 <= sRow.Index && sRow.Index < doc.Paths[pRow.Index].Segments.Count
            ? doc.Paths[pRow.Index].Segments[sRow.Index].OutputAnchorId
            : null;
        if (!TryValidateJunctionAnchorEdit(
                PathSegAnchorId,
                oldAnchor,
                candidate => doc is not null && 0 <= pRow.Index && pRow.Index < doc.Paths.Count
                    && HasDuplicateAnchorInPath(doc.Paths[pRow.Index], candidate, isWidthSegment: false, excludeIndex: sRow.Index),
                $"進路パス '{pRow.Key}' 内でアンカー",
                out string? newAnchor))
        {
            return;
        }

        JunctionCurveSegment updated = new(
            kind,
            new PoseDegreesModel(
                (double)(PathSegX.Value ?? 0m),
                (double)(PathSegY.Value ?? 0m),
                (double)(PathSegZ.Value ?? 0m),
                (double)(PathSegRotX.Value ?? 0m),
                (double)(PathSegRotY.Value ?? 0m),
                (double)(PathSegRotZ.Value ?? 0m)),
            (double)(PathSegHandleScale.Value ?? 0.5m),
            newAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' のセグメントを編集",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count && 0 <= sRow.Index && sRow.Index < draft.Paths[pRow.Index].Segments.Count)
                {
                    draft.Paths[pRow.Index].Segments[sRow.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.PathSeg.{pRow.Index}.{sRow.Index}");
    }

    private void AddPathWidth()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        if (pRow is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' に Width セグメントを追加",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count)
                {
                    draft.Paths[pRow.Index].WidthSegments.Add(new JunctionWidthSegment(JunctionWidthSegmentKind.Constant, 2.0, 2.0, AnchoredDistance.Absolute(5.0)));
                }
            });
        SelectedPathWidth.Value = PathWidths.LastOrDefault();
    }

    private void RemoveSelectedPathWidth()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionWidthRow? wRow = SelectedPathWidth.Value;
        WorldProject? project = GetProject();
        JunctionTemplateDocument? doc = GetDocument();
        if (pRow is null || wRow is null || project is null || doc is null)
        {
            return;
        }

        string? removedAnchor = 0 <= pRow.Index && pRow.Index < doc.Paths.Count && 0 <= wRow.Index && wRow.Index < doc.Paths[pRow.Index].WidthSegments.Count
            ? doc.Paths[pRow.Index].WidthSegments[wRow.Index].OutputAnchorId
            : null;
        double? resolvedS = ResolveAnchorS(doc, project, pRow.Index, isPath: true, removedAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' の Width セグメントを削除",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count)
                {
                    JunctionPathTemplateModel p = draft.Paths[pRow.Index];
                    if (0 <= wRow.Index && wRow.Index < p.WidthSegments.Count)
                    {
                        p.WidthSegments.RemoveAt(wRow.Index);
                        if (!string.IsNullOrEmpty(removedAnchor) && resolvedS.HasValue)
                        {
                            JunctionAnchorUtilities.ExpandPathAnchorReferencesToAbsolute(p, removedAnchor, resolvedS.Value);
                        }
                    }
                }
            });
    }

    private void CommitSelectedPathWidth()
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionWidthRow? wRow = SelectedPathWidth.Value;
        if (pRow is null || wRow is null)
        {
            return;
        }

        WidthIsTransition.Value = WidthKind.Value == JunctionWidthSegmentKind.TransitionTo;
        JunctionTemplateDocument? doc = GetDocument();
        string? oldAnchor = doc is not null && 0 <= pRow.Index && pRow.Index < doc.Paths.Count
            && 0 <= wRow.Index && wRow.Index < doc.Paths[pRow.Index].WidthSegments.Count
            ? doc.Paths[pRow.Index].WidthSegments[wRow.Index].OutputAnchorId
            : null;
        if (!TryValidateJunctionAnchorEdit(
                WidthAnchorId,
                oldAnchor,
                candidate => doc is not null && 0 <= pRow.Index && pRow.Index < doc.Paths.Count
                    && HasDuplicateAnchorInPath(doc.Paths[pRow.Index], candidate, isWidthSegment: true, excludeIndex: wRow.Index),
                $"進路パス '{pRow.Key}' 内でアンカー",
                out string? newAnchor))
        {
            return;
        }

        JunctionWidthSegment updated = new(
            WidthKind.Value,
            (double)(WidthLeft.Value ?? 2m),
            (double)(WidthRight.Value ?? 2m),
            BuildAnchoredDistance(WidthLengthAnchor.Value, WidthLengthOffset.Value),
            newAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"パス '{pRow.Key}' の Width を編集",
            draft =>
            {
                if (0 <= pRow.Index && pRow.Index < draft.Paths.Count && 0 <= wRow.Index && wRow.Index < draft.Paths[pRow.Index].WidthSegments.Count)
                {
                    draft.Paths[pRow.Index].WidthSegments[wRow.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.PathWidth.{pRow.Index}.{wRow.Index}");
    }

    private void MoveSelectedPath(int delta)
    {
        JunctionPathRow? row = SelectedPath.Value;
        if (row is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            static doc => doc.Paths,
            row.Index,
            delta,
            "進路パスの順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < Paths.Count)
        {
            SelectedPath.Value = Paths[nextIdx];
        }
    }

    private void MoveSelectedPathSegment(int delta)
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionSegmentRow? sRow = SelectedPathSegment.Value;
        JunctionTemplateDocument? doc = GetDocument();
        if (pRow is null || sRow is null || doc is null || pRow.Index < 0 || doc.Paths.Count <= pRow.Index)
        {
            return;
        }

        List<JunctionCurveSegment> segs = doc.Paths[pRow.Index].Segments;
        if (sRow.Index < 0 || segs.Count <= sRow.Index)
        {
            return;
        }

        // Keep ToEnd anchored as the final segment
        if (segs[sRow.Index].Kind is JunctionCurveSegmentKind.StraightToEnd or JunctionCurveSegmentKind.BezierToEnd)
        {
            return;
        }

        int targetIdx = sRow.Index + delta;
        if (targetIdx < 0 || segs.Count <= targetIdx)
        {
            return;
        }

        if (segs[targetIdx].Kind is JunctionCurveSegmentKind.StraightToEnd or JunctionCurveSegmentKind.BezierToEnd)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            d => 0 <= pRow.Index && pRow.Index < d.Paths.Count ? d.Paths[pRow.Index].Segments : null,
            sRow.Index,
            delta,
            $"パス '{pRow.Key}' のセグメント順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < PathSegments.Count)
        {
            SelectedPathSegment.Value = PathSegments[nextIdx];
        }
    }

    private void MoveSelectedPathWidth(int delta)
    {
        JunctionPathRow? pRow = SelectedPath.Value;
        JunctionWidthRow? wRow = SelectedPathWidth.Value;
        if (pRow is null || wRow is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            doc => 0 <= pRow.Index && pRow.Index < doc.Paths.Count ? doc.Paths[pRow.Index].WidthSegments : null,
            wRow.Index,
            delta,
            $"パス '{pRow.Key}' の進路幅順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < PathWidths.Count)
        {
            SelectedPathWidth.Value = PathWidths[nextIdx];
        }
    }

    private JunctionPathTemplateModel? GetSelectedPathModel()
    {
        JunctionTemplateDocument? doc = GetDocument();
        JunctionPathRow? row = SelectedPath.Value;
        return doc is not null && row is not null && 0 <= row.Index && row.Index < doc.Paths.Count
            ? doc.Paths[row.Index]
            : null;
    }
}
