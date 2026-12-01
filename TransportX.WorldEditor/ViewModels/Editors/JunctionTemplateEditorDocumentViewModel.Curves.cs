using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using R3;
using TransportX.WorldEditor.Core.Commands;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Controls;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.ViewModels.Editors;

public sealed partial class JunctionTemplateEditorDocumentViewModel
{
    private void SyncCurveInspector()
    {
        bool prevSync = IsSyncing;
        bool prevUpdate = IsUpdatingLists;
        IsSyncing = true;
        IsUpdatingLists = true;
        try
        {
            int prevSegIdx = SelectedCurveSegment.Value?.Index ?? -1;

            WorldProject? project = GetProject();
            JunctionTemplateDocument? doc = GetDocument();
            JunctionCurveRow? row = SelectedCurve.Value;
            if (project is null || doc is null || row is null || row.Index < 0 || doc.Curves.Count <= row.Index)
            {
                HasSelectedCurve.Value = false;
                CurveSegments.Clear();
                CurveRules.Clear();
                ObservableCollectionSync.SyncStrings(AvailableCurveAnchorOptions, new List<string> { AbsoluteAnchorOption });
                SyncCurveSegmentInspector();
                return;
            }

            HasSelectedCurve.Value = true;
            JunctionCurveTemplateModel curve = doc.Curves[row.Index];
            CurveKey.Value = curve.Key;
            CurveOriginKind.Value = curve.Origin.Kind;
            CurveOriginIsPortPin.Value = curve.Origin.Kind == JunctionCurveOriginKind.PortPinRelative;
            CurveOriginPortKey.Value = curve.Origin.PortKey ?? string.Empty;
            CurveOriginPinIndex.Value = curve.Origin.PinIndex;
            CurveOriginHasOffset.Value = curve.Origin.HasPortPinOffset;
            CurveOriginX.Value = (decimal)curve.Origin.Pose.X;
            CurveOriginY.Value = (decimal)curve.Origin.Pose.Y;
            CurveOriginZ.Value = (decimal)curve.Origin.Pose.Z;
            CurveOriginRotX.Value = (decimal)curve.Origin.Pose.RotationX;
            CurveOriginRotY.Value = (decimal)curve.Origin.Pose.RotationY;
            CurveOriginRotZ.Value = (decimal)curve.Origin.Pose.RotationZ;

            List<string> anchorOpts = new() { AbsoluteAnchorOption };
            IReadOnlyList<ResolvedAnchorInfo> curveAnchors = JunctionAnchorUtilities.CollectCurveAnchors(doc, project.LaneLayouts, curve);
            foreach (ResolvedAnchorInfo info in curveAnchors)
            {
                if (!anchorOpts.Contains(info.AnchorId, StringComparer.Ordinal))
                {
                    anchorOpts.Add(info.AnchorId);
                }
            }

            ObservableCollectionSync.SyncStrings(AvailableCurveAnchorOptions, anchorOpts);

            CurveSegments.Clear();
            for (int i = 0; i < curve.Segments.Count; i++)
            {
                JunctionCurveSegment seg = curve.Segments[i];
                string anc = string.IsNullOrEmpty(seg.OutputAnchorId) ? string.Empty : $" out {seg.OutputAnchorId}";
                CurveSegments.Add(new JunctionSegmentRow(i, $"#{i}: {seg.Kind} ({seg.TargetPose.X:0.#}, {seg.TargetPose.Z:0.#}){anc}"));
            }

            SelectedCurveSegment.Value = 0 <= prevSegIdx && prevSegIdx < CurveSegments.Count ? CurveSegments[prevSegIdx] : CurveSegments.FirstOrDefault();

            SyncCurveSegmentInspector();
            CurveRules.SyncFromOwner(curve.Props, curve.Extrusions);
        }
        finally
        {
            IsUpdatingLists = prevUpdate;
            IsSyncing = prevSync;
        }
    }

    private void SyncCurveSegmentInspector()
    {
        bool prevSync = IsSyncing;
        IsSyncing = true;
        try
        {
            JunctionCurveTemplateModel? curve = GetSelectedCurveModel();
            JunctionSegmentRow? row = SelectedCurveSegment.Value;
            if (curve is null || row is null || row.Index < 0 || curve.Segments.Count <= row.Index)
            {
                HasSelectedCurveSegment.Value = false;
                return;
            }

            HasSelectedCurveSegment.Value = true;
            JunctionCurveSegment seg = curve.Segments[row.Index];
            CurveSegKind.Value = seg.Kind == JunctionCurveSegmentKind.BezierTo ? JunctionCurveSegmentKind.BezierTo : JunctionCurveSegmentKind.StraightTo;
            CurveSegIsBezier.Value = seg.Kind == JunctionCurveSegmentKind.BezierTo;
            CurveSegX.Value = (decimal)seg.TargetPose.X;
            CurveSegY.Value = (decimal)seg.TargetPose.Y;
            CurveSegZ.Value = (decimal)seg.TargetPose.Z;
            CurveSegRotX.Value = (decimal)seg.TargetPose.RotationX;
            CurveSegRotY.Value = (decimal)seg.TargetPose.RotationY;
            CurveSegRotZ.Value = (decimal)seg.TargetPose.RotationZ;
            CurveSegHandleScale.Value = (decimal)seg.HandleScale;
            CurveSegAnchorId.Value = seg.OutputAnchorId ?? string.Empty;
        }
        finally
        {
            IsSyncing = prevSync;
        }
    }

    // ---- Auxiliary Curves (AddCurve) CRUD ----

    private void AddCurve()
    {
        JunctionTemplateDocument? doc = GetDocument();
        if (doc is null)
        {
            return;
        }

        string newKey = GenerateUniqueKey("Curve", doc.Curves.Select(c => c.Key));
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{newKey}' を追加",
            draft =>
            {
                JunctionCurveTemplateModel curve = new()
                {
                    Key = newKey,
                    Origin = JunctionCurveOriginModel.Absolute(PoseDegreesModel.Identity),
                };
                curve.Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.StraightTo, new PoseDegreesModel(0, 0, 20, 0, 0, 0), 0.5, null));
                draft.Curves.Add(curve);
            });
        SelectCurveIndex(Curves.Count - 1);
    }

    private void RemoveSelectedCurve()
    {
        JunctionCurveRow? row = SelectedCurve.Value;
        if (row is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{row.Key}' を削除",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Curves.Count)
                {
                    draft.Curves.RemoveAt(row.Index);
                }
            });
    }

    private void CommitSelectedCurveMeta()
    {
        JunctionCurveRow? row = SelectedCurve.Value;
        if (row is null)
        {
            return;
        }

        string key = CurveKey.Value.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        CurveOriginIsPortPin.Value = CurveOriginKind.Value == JunctionCurveOriginKind.PortPinRelative;
        PoseDegreesModel pose = new(
            (double)(CurveOriginX.Value ?? 0m),
            (double)(CurveOriginY.Value ?? 0m),
            (double)(CurveOriginZ.Value ?? 0m),
            (double)(CurveOriginRotX.Value ?? 0m),
            (double)(CurveOriginRotY.Value ?? 0m),
            (double)(CurveOriginRotZ.Value ?? 0m));

        string portKey = string.IsNullOrWhiteSpace(CurveOriginPortKey.Value)
            ? (AvailablePortKeys.FirstOrDefault() ?? string.Empty)
            : CurveOriginPortKey.Value.Trim();
        int pinIdx = int.Max(0, (int)(CurveOriginPinIndex.Value ?? 0m));

        JunctionCurveOriginModel origin = CurveOriginKind.Value == JunctionCurveOriginKind.PortPinRelative
            ? (CurveOriginHasOffset.Value
                ? JunctionCurveOriginModel.FromPortPinWithOffset(portKey, pinIdx, pose)
                : JunctionCurveOriginModel.FromPortPin(portKey, pinIdx))
            : JunctionCurveOriginModel.Absolute(pose);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{key}' を編集",
            draft =>
            {
                if (0 <= row.Index && row.Index < draft.Curves.Count)
                {
                    JunctionCurveTemplateModel c = draft.Curves[row.Index];
                    c.Key = key;
                    c.Origin = origin;
                }
            },
            $"JunctionTemplate.{TemplateKey}.CurveMeta.{row.Index}");
    }

    private void AddCurveSegment()
    {
        JunctionCurveRow? cRow = SelectedCurve.Value;
        if (cRow is null)
        {
            return;
        }

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{cRow.Key}' にセグメントを追加",
            draft =>
            {
                if (0 <= cRow.Index && cRow.Index < draft.Curves.Count)
                {
                    draft.Curves[cRow.Index].Segments.Add(new JunctionCurveSegment(JunctionCurveSegmentKind.StraightTo, new PoseDegreesModel(0, 0, 10, 0, 0, 0)));
                }
            });
        SelectedCurveSegment.Value = CurveSegments.LastOrDefault();
    }

    private void RemoveSelectedCurveSegment()
    {
        JunctionCurveRow? cRow = SelectedCurve.Value;
        JunctionSegmentRow? sRow = SelectedCurveSegment.Value;
        WorldProject? project = GetProject();
        JunctionTemplateDocument? doc = GetDocument();
        if (cRow is null || sRow is null || project is null || doc is null)
        {
            return;
        }

        string? removedAnchor = 0 <= cRow.Index && cRow.Index < doc.Curves.Count && 0 <= sRow.Index && sRow.Index < doc.Curves[cRow.Index].Segments.Count
            ? doc.Curves[cRow.Index].Segments[sRow.Index].OutputAnchorId
            : null;
        double? resolvedS = ResolveAnchorS(doc, project, cRow.Index, isPath: false, removedAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{cRow.Key}' のセグメントを削除",
            draft =>
            {
                if (0 <= cRow.Index && cRow.Index < draft.Curves.Count)
                {
                    JunctionCurveTemplateModel c = draft.Curves[cRow.Index];
                    if (0 <= sRow.Index && sRow.Index < c.Segments.Count)
                    {
                        c.Segments.RemoveAt(sRow.Index);
                        if (!string.IsNullOrEmpty(removedAnchor) && resolvedS.HasValue)
                        {
                            JunctionAnchorUtilities.ExpandCurveAnchorReferencesToAbsolute(c, removedAnchor, resolvedS.Value);
                        }
                    }
                }
            });
    }

    private void CommitSelectedCurveSegment()
    {
        JunctionCurveRow? cRow = SelectedCurve.Value;
        JunctionSegmentRow? sRow = SelectedCurveSegment.Value;
        if (cRow is null || sRow is null)
        {
            return;
        }

        CurveSegIsBezier.Value = CurveSegKind.Value == JunctionCurveSegmentKind.BezierTo;
        JunctionTemplateDocument? doc = GetDocument();
        string? oldAnchor = doc is not null && 0 <= cRow.Index && cRow.Index < doc.Curves.Count
            && 0 <= sRow.Index && sRow.Index < doc.Curves[cRow.Index].Segments.Count
            ? doc.Curves[cRow.Index].Segments[sRow.Index].OutputAnchorId
            : null;
        if (!TryValidateJunctionAnchorEdit(
                CurveSegAnchorId,
                oldAnchor,
                candidate => doc is not null && 0 <= cRow.Index && cRow.Index < doc.Curves.Count
                    && HasDuplicateAnchorInCurve(doc.Curves[cRow.Index], candidate, excludeIndex: sRow.Index),
                $"補助曲線 '{cRow.Key}' 内でアンカー",
                out string? newAnchor))
        {
            return;
        }

        JunctionCurveSegment updated = new(
            CurveSegKind.Value,
            new PoseDegreesModel(
                (double)(CurveSegX.Value ?? 0m),
                (double)(CurveSegY.Value ?? 0m),
                (double)(CurveSegZ.Value ?? 0m),
                (double)(CurveSegRotX.Value ?? 0m),
                (double)(CurveSegRotY.Value ?? 0m),
                (double)(CurveSegRotZ.Value ?? 0m)),
            (double)(CurveSegHandleScale.Value ?? 0.5m),
            newAnchor);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"補助曲線 '{cRow.Key}' のセグメントを編集",
            draft =>
            {
                if (0 <= cRow.Index && cRow.Index < draft.Curves.Count && 0 <= sRow.Index && sRow.Index < draft.Curves[cRow.Index].Segments.Count)
                {
                    draft.Curves[cRow.Index].Segments[sRow.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.CurveSeg.{cRow.Index}.{sRow.Index}");
    }

    private bool TryValidateJunctionAnchorEdit(
        BindableReactiveProperty<string> prop,
        string? oldAnchor,
        Func<string, bool> isDuplicate,
        string scopePrefix,
        out string? newAnchor)
    {
        newAnchor = string.IsNullOrWhiteSpace(prop.Value) ? null : prop.Value.Trim();
        if (string.IsNullOrEmpty(newAnchor))
        {
            return true;
        }

        string? rejectionMessage = null;
        if (!CSharpIdentifierUtilities.TryValidateAnchorId(newAnchor, out string formatError))
        {
            rejectionMessage = formatError;
        }
        else if (isDuplicate(newAnchor))
        {
            rejectionMessage = $"{scopePrefix} '{newAnchor}' が重複しています。別の名前を指定してください。";
        }

        if (rejectionMessage is null)
        {
            return true;
        }

        IsSyncing = true;
        try
        {
            prop.Value = oldAnchor ?? string.Empty;
        }
        finally
        {
            IsSyncing = false;
        }

        Workspace.LastStatusMessage.Value = rejectionMessage;
        return false;
    }

    private static bool HasDuplicateAnchorInPath(
        JunctionPathTemplateModel path,
        string candidate,
        bool isWidthSegment,
        int excludeIndex)
    {
        for (int i = 0; i < path.Segments.Count; i++)
        {
            if (!isWidthSegment && i == excludeIndex)
            {
                continue;
            }

            if (string.Equals(path.Segments[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < path.WidthSegments.Count; i++)
        {
            if (isWidthSegment && i == excludeIndex)
            {
                continue;
            }

            if (string.Equals(path.WidthSegments[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDuplicateAnchorInCurve(
        JunctionCurveTemplateModel curve,
        string candidate,
        int excludeIndex)
    {
        for (int i = 0; i < curve.Segments.Count; i++)
        {
            if (i == excludeIndex)
            {
                continue;
            }

            if (string.Equals(curve.Segments[i].OutputAnchorId, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void MoveSelectedCurve(int delta)
    {
        JunctionCurveRow? row = SelectedCurve.Value;
        if (row is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            static doc => doc.Curves,
            row.Index,
            delta,
            "補助曲線の順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < Curves.Count)
        {
            SelectedCurve.Value = Curves[nextIdx];
        }
    }

    private void MoveSelectedCurveSegment(int delta)
    {
        JunctionCurveRow? cRow = SelectedCurve.Value;
        JunctionSegmentRow? sRow = SelectedCurveSegment.Value;
        if (cRow is null || sRow is null)
        {
            return;
        }

        if (TryMoveTemplateListItem(
            doc => 0 <= cRow.Index && cRow.Index < doc.Curves.Count ? doc.Curves[cRow.Index].Segments : null,
            sRow.Index,
            delta,
            $"補助曲線 '{cRow.Key}' のセグメント順序を変更",
            out int nextIdx)
            && 0 <= nextIdx
            && nextIdx < CurveSegments.Count)
        {
            SelectedCurveSegment.Value = CurveSegments[nextIdx];
        }
    }

    private JunctionCurveTemplateModel? GetSelectedCurveModel()
    {
        JunctionTemplateDocument? doc = GetDocument();
        JunctionCurveRow? row = SelectedCurve.Value;
        return doc is not null && row is not null && 0 <= row.Index && row.Index < doc.Curves.Count
            ? doc.Curves[row.Index]
            : null;
    }

    private static double? ResolveAnchorS(
        JunctionTemplateDocument doc,
        WorldProject project,
        int itemIndex,
        bool isPath,
        string? anchorId)
    {
        if (string.IsNullOrEmpty(anchorId))
        {
            return null;
        }

        IReadOnlyList<ResolvedAnchorInfo> anchors = isPath && 0 <= itemIndex && itemIndex < doc.Paths.Count
            ? JunctionAnchorUtilities.CollectPathAnchors(doc, project.LaneLayouts, doc.Paths[itemIndex])
            : (!isPath && 0 <= itemIndex && itemIndex < doc.Curves.Count
                ? JunctionAnchorUtilities.CollectCurveAnchors(doc, project.LaneLayouts, doc.Curves[itemIndex])
                : Array.Empty<ResolvedAnchorInfo>());
        foreach (ResolvedAnchorInfo a in anchors)
        {
            if (string.Equals(a.AnchorId, anchorId, StringComparison.Ordinal))
            {
                return a.ResolvedS;
            }
        }

        return null;
    }
}
