using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Dock.Model.Mvvm.Controls;
using R3;
using TransportX.WorldEditor.Core.Localization;
using TransportX.WorldEditor.Core.Models;
using TransportX.WorldEditor.Core.Models.Assets;
using TransportX.WorldEditor.Core.Models.Placement;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Controls;

namespace TransportX.WorldEditor.ViewModels.Dock;

/// <summary>
/// Identifies one of the 7 horizontal tracks displayed in the multi-track spline timeline.

public sealed partial class TimelineToolViewModel
{
    private void CommitCurveSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null || SelectedTrackKind.Value != SplineTimelineTrackKind.Curves)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        if (idx < 0 || current.Curves.Count <= idx)
        {
            return;
        }

        SplineCurveSegment oldSeg = current.Curves[idx];
        UpdateCurveParameterState(CurveKind.Value);
        if (!TryValidateSplineAnchorEdit(current, CurveAnchorId, oldSeg.OutputAnchorId, SplineTimelineTrackKind.Curves, idx, out string? newAnchor))
        {
            return;
        }

        SplineCurveSegment updated = new(
            CurveKind.Value,
            (double)(CurveValue.Value ?? 0m),
            double.Max(0.1, (double)(CurveLength.Value ?? 50m)),
            newAnchor);

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        ExpandAnchorIfRemovedOrRenamed(current, draft, oldSeg.OutputAnchorId, newAnchor, SplineTimelineTrackKind.Curves, idx);
        draft.Curves[idx] = updated;

        IsCommitting = true;
        try
        {
            Workspace.ReplaceSplineSnapshot(
                current.Id,
                draft,
                $"Curves[{idx}] を変更",
                $"Timeline.{current.Id}.Curve.{idx}");
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void CommitGradientSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null || SelectedTrackKind.Value != SplineTimelineTrackKind.Gradients)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        if (idx < 0 || current.Gradients.Count <= idx)
        {
            return;
        }

        SplineGradientSegment oldSeg = current.Gradients[idx];
        UpdateGradientParameterState(GradientKind.Value);
        if (!TryValidateSplineAnchorEdit(current, GradientAnchorId, oldSeg.OutputAnchorId, SplineTimelineTrackKind.Gradients, idx, out string? newAnchor))
        {
            return;
        }

        SplineGradientSegment updated = new(
            GradientKind.Value,
            (double)(GradientDelta.Value ?? 0m),
            double.Max(0.1, (double)(GradientLength.Value ?? 50m)),
            newAnchor);

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        ExpandAnchorIfRemovedOrRenamed(current, draft, oldSeg.OutputAnchorId, newAnchor, SplineTimelineTrackKind.Gradients, idx);
        draft.Gradients[idx] = updated;

        IsCommitting = true;
        try
        {
            Workspace.ReplaceSplineSnapshot(
                current.Id,
                draft,
                $"Gradients[{idx}] を変更",
                $"Timeline.{current.Id}.Gradient.{idx}");
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void CommitCantSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null || SelectedTrackKind.Value != SplineTimelineTrackKind.Cants)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        if (idx < 0 || current.Cants.Count <= idx)
        {
            return;
        }

        SplineCantSegment oldSeg = current.Cants[idx];
        UpdateCantParameterState(CantKind.Value);
        if (!TryValidateSplineAnchorEdit(current, CantAnchorId, oldSeg.OutputAnchorId, SplineTimelineTrackKind.Cants, idx, out string? newAnchor))
        {
            return;
        }

        SplineCantSegment updated = new(
            CantKind.Value,
            (double)(CantTarget.Value ?? 0m),
            double.Max(0.1, (double)(CantGauge.Value ?? 1.067m)),
            double.Max(0.1, (double)(CantLength.Value ?? 50m)),
            newAnchor);

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        ExpandAnchorIfRemovedOrRenamed(current, draft, oldSeg.OutputAnchorId, newAnchor, SplineTimelineTrackKind.Cants, idx);
        draft.Cants[idx] = updated;

        IsCommitting = true;
        try
        {
            Workspace.ReplaceSplineSnapshot(
                current.Id,
                draft,
                $"Cants[{idx}] を変更",
                $"Timeline.{current.Id}.Cant.{idx}");
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private bool TryValidateSplineAnchorEdit(
        SplinePlacementNode current,
        BindableReactiveProperty<string> prop,
        string? oldAnchor,
        SplineTimelineTrackKind trackKind,
        int idx,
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
        else if (HasDuplicateAnchorInSpline(current, newAnchor, trackKind, idx))
        {
            rejectionMessage = $"同一スプライン内でアンカー '{newAnchor}' が重複しています。別の名前を指定してください。";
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

        Workspace!.LastStatusMessage.Value = rejectionMessage;
        return false;
    }

    private void UpdateCurveParameterState(SplineCurveSegmentKind kind)
    {
        CurveHasValueParameter.Value = kind != SplineCurveSegmentKind.Straight;
        CurveValueLabel.Value = EditorDisplayLabels.GetSplineCurveValueLabel(kind);
    }

    private void UpdateGradientParameterState(SplineGradientSegmentKind kind)
    {
        GradientHasDeltaParameter.Value = kind != SplineGradientSegmentKind.Constant;
        GradientDeltaLabel.Value = EditorDisplayLabels.GetSplineGradientDeltaLabel(kind);
    }

    private void UpdateCantParameterState(SplineCantSegmentKind kind)
    {
        CantHasTargetParameter.Value = kind != SplineCantSegmentKind.Constant;
        CantHasGaugeParameter.Value = kind == SplineCantSegmentKind.TransitionToHeight;
        CantTargetLabel.Value = EditorDisplayLabels.GetSplineCantTargetLabel(kind);
    }

    private static SplineSegmentTrackKind? ToSegmentTrackKind(SplineTimelineTrackKind track)
    {
        return track switch
        {
            SplineTimelineTrackKind.Curves => SplineSegmentTrackKind.Curves,
            SplineTimelineTrackKind.Gradients => SplineSegmentTrackKind.Gradients,
            SplineTimelineTrackKind.Cants => SplineSegmentTrackKind.Cants,
            _ => null,
        };
    }

    private static bool HasDuplicateAnchorInSpline(
        SplinePlacementNode node,
        string candidate,
        SplineTimelineTrackKind currentTrack,
        int excludeIndex)
    {
        return SplineAnchorUtilities.HasAnchorDefinition(
            node,
            candidate,
            ToSegmentTrackKind(currentTrack),
            excludeIndex,
            includeConnectBezier: true);
    }

    private void CommitSelectedAnchoredRule()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        SplineTimelineTrackKind? track = SelectedTrackKind.Value;
        if (Workspace is null || current is null || !track.HasValue)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        if (!IsTrackIndexValid(current, track, idx))
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        string mergeKey;
        string desc;

        switch (track.Value)
        {
            case SplineTimelineTrackKind.Props:
            {
                SplineInstancePropRule updated = new()
                {
                    Key = string.IsNullOrWhiteSpace(PropRuleKey.Value) ? null : PropRuleKey.Value.Trim(),
                    Pose = new PoseDegreesModel(
                        (double)(PropPosX.Value ?? 0m),
                        (double)(PropPosY.Value ?? 0m),
                        (double)(PropPosZ.Value ?? 0m),
                        (double)(PropRotX.Value ?? 0m),
                        (double)(PropRotY.Value ?? 0m),
                        (double)(PropRotZ.Value ?? 0m)),
                    From = ReadFromPickerDistance(),
                    Span = double.Max(0.0, (double)(PropSpan.Value ?? 0m)),
                    Interval = double.Max(0.0, (double)(PropInterval.Value ?? 0m)),
                    Count = PropCount.Value.HasValue ? int.Max(1, (int)PropCount.Value.Value) : int.MaxValue,
                };
                updated.ModelKeys.AddRange(PropModelsEditor.ModelKeys);

                draft.Props[idx] = updated;
                mergeKey = $"Timeline.{current.Id}.Prop.{idx}";
                desc = $"Props[{idx}] を変更";
                break;
            }

            case SplineTimelineTrackKind.Extrusions:
            {
                if (ExtCrossSectionKey.Value is null)
                {
                    return;
                }

                CurveExtrusionPlacementRule updated = new()
                {
                    Key = string.IsNullOrWhiteSpace(ExtRuleKey.Value) ? null : ExtRuleKey.Value.Trim(),
                    CrossSectionKey = ExtCrossSectionKey.Value.Trim(),
                    OffsetX = (double)(ExtOffsetX.Value ?? 0m),
                    OffsetY = (double)(ExtOffsetY.Value ?? 0m),
                    BaseInterval = double.Max(0.1, (double)(ExtBaseInterval.Value ?? 5m)),
                    MaxDeviation = double.Max(0.0001, (double)(ExtMaxDeviation.Value ?? 0.01m)),
                    MaxAngleDeltaDeg = double.Max(0.1, (double)(ExtMaxAngleDeltaDeg.Value ?? 2m)),
                    VIntervalScale = double.Max(0.01, (double)(ExtVIntervalScale.Value ?? 1m)),
                    VOffset = (double)(ExtVOffset.Value ?? 0m),
                    From = ReadFromPickerDistance(),
                    To = HasToDistance.Value ? ReadToPickerDistance() : null,
                };
                draft.Extrusions[idx] = updated;
                mergeKey = $"Timeline.{current.Id}.Ext.{idx}";
                desc = $"Extrusions[{idx}] を変更";
                break;
            }

            case SplineTimelineTrackKind.PropSkips:
            {
                SplineSkipRule updated = new(
                    (SkipRuleKey.Value ?? string.Empty).Trim(),
                    HasFromDistance.Value ? ReadFromPickerDistance() : null,
                    HasToDistance.Value ? ReadToPickerDistance() : null);
                draft.PropSkips[idx] = updated;
                mergeKey = $"Timeline.{current.Id}.PropSkip.{idx}";
                desc = $"SkipProp[{idx}] を変更";
                break;
            }

            case SplineTimelineTrackKind.ExtrusionSkips:
            {
                SplineSkipRule updated = new(
                    (SkipRuleKey.Value ?? string.Empty).Trim(),
                    HasFromDistance.Value ? ReadFromPickerDistance() : null,
                    HasToDistance.Value ? ReadToPickerDistance() : null);
                draft.ExtrusionSkips[idx] = updated;
                mergeKey = $"Timeline.{current.Id}.ExtSkip.{idx}";
                desc = $"SkipExtrusion[{idx}] を変更";
                break;
            }

            default:
                return;
        }

        IsCommitting = true;
        try
        {
            Workspace.ReplaceSplineSnapshot(current.Id, draft, desc, mergeKey);
        }
        finally
        {
            IsCommitting = false;
        }
    }

    private void AddCurveSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.Curves.Count;
        draft.Curves.Add(new SplineCurveSegment(SplineCurveSegmentKind.Straight, 0.0, 25.0, null));
        SelectedTrackKind.Value = SplineTimelineTrackKind.Curves;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, $"Curves にセグメントを追加");
    }

    private void AddGradientSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.Gradients.Count;
        double len = double.Max(10.0, SplineAnchorUtilities.ComputeCurveTotalLength(current) / double.Max(1, draft.Gradients.Count + 1));
        draft.Gradients.Add(new SplineGradientSegment(SplineGradientSegmentKind.Constant, 0.0, double.Round(len, 2)));
        SelectedTrackKind.Value = SplineTimelineTrackKind.Gradients;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Gradients にセグメントを追加");
    }

    private void AddCantSegment()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.Cants.Count;
        double len = double.Max(10.0, SplineAnchorUtilities.ComputeCurveTotalLength(current) / double.Max(1, draft.Cants.Count + 1));
        draft.Cants.Add(new SplineCantSegment(SplineCantSegmentKind.Constant, 0.0, 1.067, double.Round(len, 2)));
        SelectedTrackKind.Value = SplineTimelineTrackKind.Cants;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Cants にセグメントを追加");
    }

    private void AddPropOverride()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.Props.Count;
        SplineInstancePropRule rule = new()
        {
            Key = $"Prop{idx + 1}",
            From = AnchoredDistance.Zero,
            Span = 0.0,
            Interval = 20.0,
            Count = int.MaxValue,
        };
        if (0 < AvailableModelKeys.Count)
        {
            rule.ModelKeys.Add(AvailableModelKeys[0]);
        }

        draft.Props.Add(rule);
        SelectedTrackKind.Value = SplineTimelineTrackKind.Props;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Spline に Prop ルールを追加");
    }

    private void AddPropSkip()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        string defaultKey = ResolveDefaultSkipKey(current, isProp: true);
        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.PropSkips.Count;
        draft.PropSkips.Add(new SplineSkipRule(defaultKey, AnchoredDistance.Zero, AnchoredDistance.Absolute(double.Min(10.0, TotalCurveLength.Value))));
        SelectedTrackKind.Value = SplineTimelineTrackKind.PropSkips;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Spline に SkipProp ルールを追加");
    }

    private void AddExtrusionOverride()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.Extrusions.Count;
        draft.Extrusions.Add(new CurveExtrusionPlacementRule
        {
            Key = $"Ext{idx + 1}",
            CrossSectionKey = AvailableCrossSectionKeys.FirstOrDefault() ?? string.Empty,
            From = AnchoredDistance.Zero,
        });
        SelectedTrackKind.Value = SplineTimelineTrackKind.Extrusions;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Spline に Extrusion ルールを追加");
    }

    private void AddExtrusionSkip()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        if (Workspace is null || current is null)
        {
            return;
        }

        string defaultKey = ResolveDefaultSkipKey(current, isProp: false);
        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int idx = draft.ExtrusionSkips.Count;
        draft.ExtrusionSkips.Add(new SplineSkipRule(defaultKey, AnchoredDistance.Zero, AnchoredDistance.Absolute(double.Min(10.0, TotalCurveLength.Value))));
        SelectedTrackKind.Value = SplineTimelineTrackKind.ExtrusionSkips;
        SelectedItemIndex.Value = idx;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, "Spline に SkipExtrusion ルールを追加");
    }

    public void RemoveSelectedItem()
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        SplineTimelineTrackKind? track = SelectedTrackKind.Value;
        if (Workspace is null || current is null || !track.HasValue)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        if (!IsTrackIndexValid(current, track, idx))
        {
            return;
        }

        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);
        int expandedCount = 0;

        switch (track.Value)
        {
            case SplineTimelineTrackKind.Curves:
            {
                string? anchorId = current.Curves[idx].OutputAnchorId;
                expandedCount = ExpandAnchorBeforeRemoval(current, draft, anchorId, track.Value, idx);
                draft.Curves.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.Curves.Count ? int.Clamp(idx, 0, draft.Curves.Count - 1) : -1;
                break;
            }

            case SplineTimelineTrackKind.Gradients:
            {
                string? anchorId = current.Gradients[idx].OutputAnchorId;
                expandedCount = ExpandAnchorBeforeRemoval(current, draft, anchorId, track.Value, idx);
                draft.Gradients.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.Gradients.Count ? int.Clamp(idx, 0, draft.Gradients.Count - 1) : -1;
                break;
            }

            case SplineTimelineTrackKind.Cants:
            {
                string? anchorId = current.Cants[idx].OutputAnchorId;
                expandedCount = ExpandAnchorBeforeRemoval(current, draft, anchorId, track.Value, idx);
                draft.Cants.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.Cants.Count ? int.Clamp(idx, 0, draft.Cants.Count - 1) : -1;
                break;
            }

            case SplineTimelineTrackKind.Props:
                draft.Props.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.Props.Count ? int.Clamp(idx, 0, draft.Props.Count - 1) : -1;
                break;

            case SplineTimelineTrackKind.PropSkips:
                draft.PropSkips.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.PropSkips.Count ? int.Clamp(idx, 0, draft.PropSkips.Count - 1) : -1;
                break;

            case SplineTimelineTrackKind.Extrusions:
                draft.Extrusions.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.Extrusions.Count ? int.Clamp(idx, 0, draft.Extrusions.Count - 1) : -1;
                break;

            case SplineTimelineTrackKind.ExtrusionSkips:
                draft.ExtrusionSkips.RemoveAt(idx);
                SelectedItemIndex.Value = 0 < draft.ExtrusionSkips.Count ? int.Clamp(idx, 0, draft.ExtrusionSkips.Count - 1) : -1;
                break;
        }

        string desc = 0 < expandedCount
            ? $"{track.Value}[{idx}] を削除 (アンカー参照 {expandedCount} 件を絶対距離へ展開)"
            : $"{track.Value}[{idx}] を削除";
        Workspace.ReplaceSplineSnapshot(current.Id, draft, desc);
        if (0 < expandedCount)
        {
            Workspace.LastStatusMessage.Value = $"削除されたアンカーの相対参照 {expandedCount} 件を絶対距離 (m) に自動展開しました。";
        }
    }

    private void MoveSelectedItem(int delta)
    {
        SplinePlacementNode? current = Workspace?.FindSpline(Workspace.SelectedSplineId.Value);
        SplineTimelineTrackKind? track = SelectedTrackKind.Value;
        if (Workspace is null || current is null || !track.HasValue)
        {
            return;
        }

        int idx = SelectedItemIndex.Value;
        int target = idx + delta;
        SplinePlacementNode draft = SplineAnchorUtilities.DeepCloneSpline(current);

        switch (track.Value)
        {
            case SplineTimelineTrackKind.Curves:
                if (idx < 0 || draft.Curves.Count <= idx || target < 0 || draft.Curves.Count <= target)
                {
                    return;
                }

                (draft.Curves[idx], draft.Curves[target]) = (draft.Curves[target], draft.Curves[idx]);
                break;

            case SplineTimelineTrackKind.Gradients:
                if (idx < 0 || draft.Gradients.Count <= idx || target < 0 || draft.Gradients.Count <= target)
                {
                    return;
                }

                (draft.Gradients[idx], draft.Gradients[target]) = (draft.Gradients[target], draft.Gradients[idx]);
                break;

            case SplineTimelineTrackKind.Cants:
                if (idx < 0 || draft.Cants.Count <= idx || target < 0 || draft.Cants.Count <= target)
                {
                    return;
                }

                (draft.Cants[idx], draft.Cants[target]) = (draft.Cants[target], draft.Cants[idx]);
                break;

            default:
                return;
        }

        SelectedItemIndex.Value = target;
        Workspace.ReplaceSplineSnapshot(current.Id, draft, $"{track.Value} セグメントの順序を変更");
    }

    private static int ExpandAnchorBeforeRemoval(
        SplinePlacementNode original,
        SplinePlacementNode draft,
        string? removedAnchorId,
        SplineTimelineTrackKind removedFromTrack,
        int removedIndex)
    {
        SplineSegmentTrackKind? trackKind = ToSegmentTrackKind(removedFromTrack);
        return trackKind.HasValue
            ? SplineAnchorUtilities.ExpandAnchorBeforeRemoval(original, draft, removedAnchorId, trackKind.Value, removedIndex)
            : 0;
    }

    private static void ExpandAnchorIfRemovedOrRenamed(
        SplinePlacementNode original,
        SplinePlacementNode draft,
        string? oldAnchorId,
        string? newAnchorId,
        SplineTimelineTrackKind editedTrack,
        int editedIndex)
    {
        SplineSegmentTrackKind? trackKind = ToSegmentTrackKind(editedTrack);
        if (trackKind.HasValue)
        {
            SplineAnchorUtilities.ExpandAnchorIfRemovedOrRenamed(original, draft, oldAnchorId, newAnchorId, trackKind.Value, editedIndex);
        }
    }

    private void RebuildAvailableSkipKeys(SplinePlacementNode spline, bool isProp, string? currentKey)
    {
        List<string> nextKeys = CollectCandidateSkipKeys(spline, isProp);
        if (!string.IsNullOrWhiteSpace(currentKey) && !nextKeys.Contains(currentKey, StringComparer.Ordinal))
        {
            nextKeys.Add(currentKey);
        }

        ObservableCollectionSync.SyncStrings(AvailableSkipKeys, nextKeys, deferOnUiThread: IsCommitting);
    }

    private List<string> CollectCandidateSkipKeys(SplinePlacementNode spline, bool isProp)
    {
        List<string> keys = new();
        void AddIfNew(string? rawKey)
        {
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                string trimmed = rawKey.Trim();
                if (!keys.Contains(trimmed, StringComparer.Ordinal))
                {
                    keys.Add(trimmed);
                }
            }
        }

        WorldProject? project = Workspace?.CurrentProject.Value;
        if (project is not null
            && !string.IsNullOrEmpty(spline.TemplateKey)
            && project.SplineTemplates.TryGetValue(spline.TemplateKey, out SplineTemplateDocument? tpl))
        {
            if (isProp)
            {
                foreach (SplineTemplatePropRule p in tpl.Props)
                {
                    AddIfNew(p.Key);
                }
            }
            else
            {
                foreach (SplineTemplateExtrusionRule ext in tpl.Extrusions)
                {
                    AddIfNew(ext.Key);
                }
            }
        }

        if (isProp)
        {
            foreach (SplineInstancePropRule p in spline.Props)
            {
                AddIfNew(p.Key);
            }
        }
        else
        {
            foreach (CurveExtrusionPlacementRule ext in spline.Extrusions)
            {
                AddIfNew(ext.Key);
            }
        }

        return keys;
    }

    private string ResolveDefaultSkipKey(SplinePlacementNode spline, bool isProp)
    {
        List<string> keys = CollectCandidateSkipKeys(spline, isProp);
        return 0 < keys.Count ? keys[0] : string.Empty;
    }

    private static (double StartS, double EndS, bool Unresolved) ResolveSkipSpan(
        SplineSkipRule skip,
        IReadOnlyDictionary<string, double> anchorMap,
        double totalLength)
    {
        bool fromOk = true;
        double startS = 0.0;
        if (skip.From.HasValue)
        {
            fromOk = skip.From.Value.TryResolve(anchorMap, out startS);
            if (!fromOk)
            {
                startS = 0.0;
            }
        }

        bool toOk = true;
        double endS = totalLength;
        if (skip.To.HasValue)
        {
            toOk = skip.To.Value.TryResolve(anchorMap, out endS);
            if (!toOk)
            {
                endS = totalLength;
            }
        }

        return (startS, double.Max(startS, endS), !(fromOk && toOk));
    }
}
