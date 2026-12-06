using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using R3;
using TransportX.WorldEditor.Core.Models.Primitives;
using TransportX.WorldEditor.Core.Models.Templates;
using TransportX.WorldEditor.Services;
using TransportX.WorldEditor.ViewModels.Controls;

namespace TransportX.WorldEditor.ViewModels.Editors;

/// <summary>
/// Reusable sub-ViewModel for editing curve-attached <c>PutExtrusion</c> and <c>PutProp</c> rule lists
/// shared between <see cref="JunctionPathTemplateModel"/> and <see cref="JunctionCurveTemplateModel"/>
/// inside <see cref="JunctionTemplateEditorDocumentViewModel"/>.
/// </summary>
public sealed class CurveRulesEditorViewModel : IDisposable
{
    public const string AbsoluteAnchorOption = "(絶対距離)";

    public readonly record struct OwnerContext(
        int Index,
        string Key,
        List<CurvePropPlacementRule> Props,
        List<CurveExtrusionPlacementRule> Extrusions);

    private readonly CompositeDisposable Disposables = new();
    private readonly WorldWorkspaceService Workspace;
    private readonly string TemplateKey;
    private readonly string OwnerLabel;
    private readonly string MergePrefix;
    private readonly Func<OwnerContext?> GetSelectedOwner;
    private readonly Func<JunctionTemplateDocument, int, List<CurvePropPlacementRule>?> SelectDraftProps;
    private readonly Func<JunctionTemplateDocument, int, List<CurveExtrusionPlacementRule>?> SelectDraftExtrusions;
    private readonly Func<bool> IsParentSyncing;
    private readonly Func<bool> IsParentUpdatingLists;
    private readonly Func<Func<JunctionTemplateDocument, List<CurvePropPlacementRule>?>, int, int, string, (bool Moved, int NextIndex)> TryMovePropItem;
    private readonly Func<Func<JunctionTemplateDocument, List<CurveExtrusionPlacementRule>?>, int, int, string, (bool Moved, int NextIndex)> TryMoveExtrusionItem;

    private bool IsLocalSyncing;

    public string ExtrusionSectionTitle { get; }
    public ObservableCollection<string> AvailableModelKeys { get; }
    public ObservableCollection<string> AvailableCrossSectionKeys { get; }
    public ObservableCollection<string> AvailableAnchorOptions { get; }

    public ObservableCollection<JunctionRulePropRow> Props { get; } = new();
    public BindableReactiveProperty<JunctionRulePropRow?> SelectedProp { get; }
    public BindableReactiveProperty<bool> HasSelectedProp { get; }
    public PropModelKeysEditorViewModel PropModelsEditor { get; }
    public BindableReactiveProperty<decimal?> PropPosX { get; }
    public BindableReactiveProperty<decimal?> PropPosY { get; }
    public BindableReactiveProperty<decimal?> PropPosZ { get; }
    public BindableReactiveProperty<decimal?> PropRotX { get; }
    public BindableReactiveProperty<decimal?> PropRotY { get; }
    public BindableReactiveProperty<decimal?> PropRotZ { get; }
    public BindableReactiveProperty<string> PropFromAnchor { get; }
    public BindableReactiveProperty<decimal?> PropFromOffset { get; }
    public BindableReactiveProperty<decimal?> PropSpan { get; }
    public BindableReactiveProperty<decimal?> PropInterval { get; }
    public BindableReactiveProperty<decimal?> PropCount { get; }

    public ObservableCollection<JunctionRuleExtrusionRow> Extrusions { get; } = new();
    public BindableReactiveProperty<JunctionRuleExtrusionRow?> SelectedExtrusion { get; }
    public BindableReactiveProperty<bool> HasSelectedExtrusion { get; }
    public BindableReactiveProperty<string> ExtKey { get; }
    public BindableReactiveProperty<string> ExtCrossSectionKey { get; }
    public BindableReactiveProperty<decimal?> ExtOffsetX { get; }
    public BindableReactiveProperty<decimal?> ExtOffsetY { get; }
    public BindableReactiveProperty<string> ExtFromAnchor { get; }
    public BindableReactiveProperty<decimal?> ExtFromOffset { get; }
    public BindableReactiveProperty<bool> ExtHasTo { get; }
    public BindableReactiveProperty<string> ExtToAnchor { get; }
    public BindableReactiveProperty<decimal?> ExtToOffset { get; }

    public ReactiveCommand<Unit> AddPropCommand { get; }
    public ReactiveCommand<Unit> RemovePropCommand { get; }
    public ReactiveCommand<Unit> MovePropUpCommand { get; }
    public ReactiveCommand<Unit> MovePropDownCommand { get; }
    public ReactiveCommand<Unit> AddExtrusionCommand { get; }
    public ReactiveCommand<Unit> RemoveExtrusionCommand { get; }
    public ReactiveCommand<Unit> MoveExtrusionUpCommand { get; }
    public ReactiveCommand<Unit> MoveExtrusionDownCommand { get; }

    public CurveRulesEditorViewModel(
        WorldWorkspaceService workspace,
        string templateKey,
        string ownerLabel,
        string mergePrefix,
        string extrusionSectionTitle,
        ObservableCollection<string> availableModelKeys,
        ObservableCollection<string> availableCrossSectionKeys,
        ObservableCollection<string> availableAnchorOptions,
        Func<OwnerContext?> getSelectedOwner,
        Func<JunctionTemplateDocument, int, List<CurvePropPlacementRule>?> selectDraftProps,
        Func<JunctionTemplateDocument, int, List<CurveExtrusionPlacementRule>?> selectDraftExtrusions,
        Func<bool> isParentSyncing,
        Func<bool> isParentUpdatingLists,
        Func<Func<JunctionTemplateDocument, List<CurvePropPlacementRule>?>, int, int, string, (bool Moved, int NextIndex)> tryMovePropItem,
        Func<Func<JunctionTemplateDocument, List<CurveExtrusionPlacementRule>?>, int, int, string, (bool Moved, int NextIndex)> tryMoveExtrusionItem)
    {
        Workspace = workspace;
        TemplateKey = templateKey;
        OwnerLabel = ownerLabel;
        MergePrefix = mergePrefix;
        ExtrusionSectionTitle = extrusionSectionTitle;
        AvailableModelKeys = availableModelKeys;
        AvailableCrossSectionKeys = availableCrossSectionKeys;
        AvailableAnchorOptions = availableAnchorOptions;
        GetSelectedOwner = getSelectedOwner;
        SelectDraftProps = selectDraftProps;
        SelectDraftExtrusions = selectDraftExtrusions;
        IsParentSyncing = isParentSyncing;
        IsParentUpdatingLists = isParentUpdatingLists;
        TryMovePropItem = tryMovePropItem;
        TryMoveExtrusionItem = tryMoveExtrusionItem;

        SelectedProp = new BindableReactiveProperty<JunctionRulePropRow?>(null).AddTo(Disposables);
        HasSelectedProp = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        PropModelsEditor = new PropModelKeysEditorViewModel(
            AvailableModelKeys,
            _ =>
            {
                if (!IsSyncingAny())
                {
                    CommitSelectedProp();
                }
            }).AddTo(Disposables);
        PropPosX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropPosY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropPosZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropRotZ = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropFromAnchor = new BindableReactiveProperty<string>(AbsoluteAnchorOption).AddTo(Disposables);
        PropFromOffset = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropSpan = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        PropInterval = new BindableReactiveProperty<decimal?>(1m).AddTo(Disposables);
        PropCount = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        SelectedExtrusion = new BindableReactiveProperty<JunctionRuleExtrusionRow?>(null).AddTo(Disposables);
        HasSelectedExtrusion = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ExtKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        ExtCrossSectionKey = new BindableReactiveProperty<string>(string.Empty).AddTo(Disposables);
        ExtOffsetX = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        ExtOffsetY = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        ExtFromAnchor = new BindableReactiveProperty<string>(AbsoluteAnchorOption).AddTo(Disposables);
        ExtFromOffset = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);
        ExtHasTo = new BindableReactiveProperty<bool>(false).AddTo(Disposables);
        ExtToAnchor = new BindableReactiveProperty<string>(AbsoluteAnchorOption).AddTo(Disposables);
        ExtToOffset = new BindableReactiveProperty<decimal?>(0m).AddTo(Disposables);

        AddPropCommand = new ReactiveCommand<Unit>(_ => AddProp()).AddTo(Disposables);
        RemovePropCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedProp()).AddTo(Disposables);
        MovePropUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedProp(-1)).AddTo(Disposables);
        MovePropDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedProp(1)).AddTo(Disposables);

        AddExtrusionCommand = new ReactiveCommand<Unit>(_ => AddExtrusion()).AddTo(Disposables);
        RemoveExtrusionCommand = new ReactiveCommand<Unit>(_ => RemoveSelectedExtrusion()).AddTo(Disposables);
        MoveExtrusionUpCommand = new ReactiveCommand<Unit>(_ => MoveSelectedExtrusion(-1)).AddTo(Disposables);
        MoveExtrusionDownCommand = new ReactiveCommand<Unit>(_ => MoveSelectedExtrusion(1)).AddTo(Disposables);

        SelectedProp.Subscribe(_ =>
        {
            if (!IsParentUpdatingLists())
            {
                SyncPropInspector();
            }
        }).AddTo(Disposables);
        HookCommit(PropPosX, CommitSelectedProp);
        HookCommit(PropPosY, CommitSelectedProp);
        HookCommit(PropPosZ, CommitSelectedProp);
        HookCommit(PropRotX, CommitSelectedProp);
        HookCommit(PropRotY, CommitSelectedProp);
        HookCommit(PropRotZ, CommitSelectedProp);
        HookCommit(PropFromAnchor, CommitSelectedProp);
        HookCommit(PropFromOffset, CommitSelectedProp);
        HookCommit(PropSpan, CommitSelectedProp);
        HookCommit(PropInterval, CommitSelectedProp);
        HookCommit(PropCount, CommitSelectedProp);

        SelectedExtrusion.Subscribe(_ =>
        {
            if (!IsParentUpdatingLists())
            {
                SyncExtrusionInspector();
            }
        }).AddTo(Disposables);
        HookCommit(ExtKey, CommitSelectedExtrusion);
        HookCommit(ExtCrossSectionKey, CommitSelectedExtrusion);
        HookCommit(ExtOffsetX, CommitSelectedExtrusion);
        HookCommit(ExtOffsetY, CommitSelectedExtrusion);
        HookCommit(ExtFromAnchor, CommitSelectedExtrusion);
        HookCommit(ExtFromOffset, CommitSelectedExtrusion);
        HookCommit(ExtHasTo, CommitSelectedExtrusion);
        HookCommit(ExtToAnchor, CommitSelectedExtrusion);
        HookCommit(ExtToOffset, CommitSelectedExtrusion);
    }

    public void Clear()
    {
        Props.Clear();
        Extrusions.Clear();
        SelectedProp.Value = null;
        SelectedExtrusion.Value = null;
        HasSelectedProp.Value = false;
        HasSelectedExtrusion.Value = false;
        PropModelsEditor.SetKeys(Array.Empty<string>());
    }

    public void SyncFromOwner(IReadOnlyList<CurvePropPlacementRule> props, IReadOnlyList<CurveExtrusionPlacementRule> extrusions)
    {
        int prevPropIdx = SelectedProp.Value?.Index ?? -1;
        int prevExtIdx = SelectedExtrusion.Value?.Index ?? -1;

        Props.Clear();
        for (int i = 0; i < props.Count; i++)
        {
            CurvePropPlacementRule pr = props[i];
            Props.Add(new JunctionRulePropRow(i, $"[{string.Join(',', pr.ModelKeys)}] from={pr.From} iv={pr.Interval:0.#}"));
        }

        Extrusions.Clear();
        for (int i = 0; i < extrusions.Count; i++)
        {
            CurveExtrusionPlacementRule ex = extrusions[i];
            string toStr = ex.To.HasValue ? $" to={ex.To.Value}" : string.Empty;
            Extrusions.Add(new JunctionRuleExtrusionRow(i, $"{ex.CrossSectionKey} dx={ex.OffsetX:0.##} from={ex.From}{toStr}"));
        }

        SelectedProp.Value = 0 <= prevPropIdx && prevPropIdx < Props.Count ? Props[prevPropIdx] : Props.FirstOrDefault();
        SelectedExtrusion.Value = 0 <= prevExtIdx && prevExtIdx < Extrusions.Count ? Extrusions[prevExtIdx] : Extrusions.FirstOrDefault();

        SyncPropInspector();
        SyncExtrusionInspector();
    }

    public void SyncPropInspector()
    {
        bool prevSync = IsLocalSyncing;
        IsLocalSyncing = true;
        try
        {
            OwnerContext? owner = GetSelectedOwner();
            JunctionRulePropRow? row = SelectedProp.Value;
            if (!owner.HasValue || row is null || row.Index < 0 || owner.Value.Props.Count <= row.Index)
            {
                HasSelectedProp.Value = false;
                PropModelsEditor.SetKeys(Array.Empty<string>());
                return;
            }

            HasSelectedProp.Value = true;
            CurvePropPlacementRule pr = owner.Value.Props[row.Index];
            PropModelsEditor.SetKeys(pr.ModelKeys);
            PropPosX.Value = (decimal)pr.Pose.X;
            PropPosY.Value = (decimal)pr.Pose.Y;
            PropPosZ.Value = (decimal)pr.Pose.Z;
            PropRotX.Value = (decimal)pr.Pose.RotationX;
            PropRotY.Value = (decimal)pr.Pose.RotationY;
            PropRotZ.Value = (decimal)pr.Pose.RotationZ;
            PropFromAnchor.Value = string.IsNullOrEmpty(pr.From.AnchorId) ? AbsoluteAnchorOption : pr.From.AnchorId;
            PropFromOffset.Value = (decimal)pr.From.Offset;
            PropSpan.Value = (decimal)pr.Span;
            PropInterval.Value = (decimal)pr.Interval;
            PropCount.Value = pr.Count == int.MaxValue ? 0m : pr.Count;
        }
        finally
        {
            IsLocalSyncing = prevSync;
        }
    }

    public void SyncExtrusionInspector()
    {
        bool prevSync = IsLocalSyncing;
        IsLocalSyncing = true;
        try
        {
            OwnerContext? owner = GetSelectedOwner();
            JunctionRuleExtrusionRow? row = SelectedExtrusion.Value;
            if (!owner.HasValue || row is null || row.Index < 0 || owner.Value.Extrusions.Count <= row.Index)
            {
                HasSelectedExtrusion.Value = false;
                return;
            }

            HasSelectedExtrusion.Value = true;
            CurveExtrusionPlacementRule ex = owner.Value.Extrusions[row.Index];
            ExtKey.Value = ex.Key ?? string.Empty;
            ExtCrossSectionKey.Value = ex.CrossSectionKey;
            ExtOffsetX.Value = (decimal)ex.OffsetX;
            ExtOffsetY.Value = (decimal)ex.OffsetY;
            ExtFromAnchor.Value = string.IsNullOrEmpty(ex.From.AnchorId) ? AbsoluteAnchorOption : ex.From.AnchorId;
            ExtFromOffset.Value = (decimal)ex.From.Offset;
            ExtHasTo.Value = ex.To.HasValue;
            ExtToAnchor.Value = ex.To.HasValue && !string.IsNullOrEmpty(ex.To.Value.AnchorId) ? ex.To.Value.AnchorId : AbsoluteAnchorOption;
            ExtToOffset.Value = ex.To.HasValue ? (decimal)ex.To.Value.Offset : 0m;
        }
        finally
        {
            IsLocalSyncing = prevSync;
        }
    }

    private void AddProp()
    {
        OwnerContext? owner = GetSelectedOwner();
        if (!owner.HasValue)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        string defaultModel = AvailableModelKeys.FirstOrDefault() ?? string.Empty;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' に PutProp を追加",
            draft =>
            {
                List<CurvePropPlacementRule>? list = SelectDraftProps(draft, ownerIdx);
                if (list is not null)
                {
                    CurvePropPlacementRule rule = new() { Interval = 1.0, Count = int.MaxValue };
                    if (!string.IsNullOrEmpty(defaultModel))
                    {
                        rule.ModelKeys.Add(defaultModel);
                    }

                    list.Add(rule);
                }
            });
        SelectedProp.Value = Props.LastOrDefault();
    }

    private void RemoveSelectedProp()
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRulePropRow? rRow = SelectedProp.Value;
        if (!owner.HasValue || rRow is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' の PutProp を削除",
            draft =>
            {
                List<CurvePropPlacementRule>? list = SelectDraftProps(draft, ownerIdx);
                if (list is not null && 0 <= rRow.Index && rRow.Index < list.Count)
                {
                    list.RemoveAt(rRow.Index);
                }
            });
    }

    private void MoveSelectedProp(int delta)
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRulePropRow? rRow = SelectedProp.Value;
        if (!owner.HasValue || rRow is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        (bool moved, int nextIdx) = TryMovePropItem(
            doc => SelectDraftProps(doc, ownerIdx),
            rRow.Index,
            delta,
            $"{OwnerLabel} '{owner.Value.Key}' の PutProp 順序を変更");
        if (moved && 0 <= nextIdx && nextIdx < Props.Count)
        {
            SelectedProp.Value = Props[nextIdx];
        }
    }

    private void CommitSelectedProp()
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRulePropRow? rRow = SelectedProp.Value;
        if (!owner.HasValue || rRow is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        CurvePropPlacementRule updated = BuildPropRuleFromInputs(
            PropModelsEditor.ModelKeys,
            PropPosX.Value,
            PropPosY.Value,
            PropPosZ.Value,
            PropRotX.Value,
            PropRotY.Value,
            PropRotZ.Value,
            PropFromAnchor.Value,
            PropFromOffset.Value,
            PropSpan.Value,
            PropInterval.Value,
            PropCount.Value);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' の PutProp を編集",
            draft =>
            {
                List<CurvePropPlacementRule>? list = SelectDraftProps(draft, ownerIdx);
                if (list is not null && 0 <= rRow.Index && rRow.Index < list.Count)
                {
                    list[rRow.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.{MergePrefix}Prop.{ownerIdx}.{rRow.Index}");
    }

    private void AddExtrusion()
    {
        OwnerContext? owner = GetSelectedOwner();
        if (!owner.HasValue)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        string defaultCs = AvailableCrossSectionKeys.FirstOrDefault() ?? string.Empty;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' に PutExtrusion を追加",
            draft =>
            {
                List<CurveExtrusionPlacementRule>? list = SelectDraftExtrusions(draft, ownerIdx);
                if (list is not null)
                {
                    list.Add(new CurveExtrusionPlacementRule { CrossSectionKey = defaultCs });
                }
            });
        SelectedExtrusion.Value = Extrusions.LastOrDefault();
    }

    private void RemoveSelectedExtrusion()
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRuleExtrusionRow? eRow = SelectedExtrusion.Value;
        if (!owner.HasValue || eRow is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' の PutExtrusion を削除",
            draft =>
            {
                List<CurveExtrusionPlacementRule>? list = SelectDraftExtrusions(draft, ownerIdx);
                if (list is not null && 0 <= eRow.Index && eRow.Index < list.Count)
                {
                    list.RemoveAt(eRow.Index);
                }
            });
    }

    private void MoveSelectedExtrusion(int delta)
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRuleExtrusionRow? eRow = SelectedExtrusion.Value;
        if (!owner.HasValue || eRow is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        (bool moved, int nextIdx) = TryMoveExtrusionItem(
            doc => SelectDraftExtrusions(doc, ownerIdx),
            eRow.Index,
            delta,
            $"{OwnerLabel} '{owner.Value.Key}' の PutExtrusion 順序を変更");
        if (moved && 0 <= nextIdx && nextIdx < Extrusions.Count)
        {
            SelectedExtrusion.Value = Extrusions[nextIdx];
        }
    }

    private void CommitSelectedExtrusion()
    {
        OwnerContext? owner = GetSelectedOwner();
        JunctionRuleExtrusionRow? eRow = SelectedExtrusion.Value;
        if (!owner.HasValue || eRow is null || ExtCrossSectionKey.Value is null)
        {
            return;
        }

        int ownerIdx = owner.Value.Index;
        CurveExtrusionPlacementRule updated = BuildExtrusionRuleFromInputs(
            ExtKey.Value,
            ExtCrossSectionKey.Value,
            ExtOffsetX.Value,
            ExtOffsetY.Value,
            ExtFromAnchor.Value,
            ExtFromOffset.Value,
            ExtHasTo.Value,
            ExtToAnchor.Value,
            ExtToOffset.Value);

        Workspace.MutateJunctionTemplate(
            TemplateKey,
            $"{OwnerLabel} '{owner.Value.Key}' の PutExtrusion を編集",
            draft =>
            {
                List<CurveExtrusionPlacementRule>? list = SelectDraftExtrusions(draft, ownerIdx);
                if (list is not null && 0 <= eRow.Index && eRow.Index < list.Count)
                {
                    list[eRow.Index] = updated;
                }
            },
            $"JunctionTemplate.{TemplateKey}.{MergePrefix}Ext.{ownerIdx}.{eRow.Index}");
    }

    private bool IsSyncingAny() => IsLocalSyncing || IsParentSyncing();

    private void HookCommit<T>(BindableReactiveProperty<T> prop, Action commit)
    {
        prop.Skip(1).Subscribe(_ =>
        {
            if (!IsSyncingAny())
            {
                commit();
            }
        }).AddTo(Disposables);
    }

    public static AnchoredDistance BuildAnchoredDistance(string anchorOption, decimal? offset)
    {
        double val = (double)(offset ?? 0m);
        return string.IsNullOrWhiteSpace(anchorOption) || string.Equals(anchorOption, AbsoluteAnchorOption, StringComparison.Ordinal)
            ? AnchoredDistance.Absolute(val)
            : AnchoredDistance.RelativeTo(anchorOption.Trim(), val);
    }

    public static CurvePropPlacementRule BuildPropRuleFromInputs(
        IReadOnlyList<string> modelKeys,
        decimal? x,
        decimal? y,
        decimal? z,
        decimal? rx,
        decimal? ry,
        decimal? rz,
        string fromAnchor,
        decimal? fromOffset,
        decimal? span,
        decimal? interval,
        decimal? count)
    {
        CurvePropPlacementRule rule = new()
        {
            Pose = new PoseDegreesModel(
                (double)(x ?? 0m),
                (double)(y ?? 0m),
                (double)(z ?? 0m),
                (double)(rx ?? 0m),
                (double)(ry ?? 0m),
                (double)(rz ?? 0m)),
            From = BuildAnchoredDistance(fromAnchor, fromOffset),
            Span = (double)(span ?? 0m),
            Interval = double.Max(0.0, (double)(interval ?? 1m)),
            Count = count.HasValue && 0m < count.Value ? (int)count.Value : int.MaxValue,
        };
        rule.ModelKeys.AddRange(modelKeys);
        return rule;
    }

    public static CurveExtrusionPlacementRule BuildExtrusionRuleFromInputs(
        string key,
        string crossSectionKey,
        decimal? dx,
        decimal? dy,
        string fromAnchor,
        decimal? fromOffset,
        bool hasTo,
        string toAnchor,
        decimal? toOffset)
    {
        return new CurveExtrusionPlacementRule
        {
            Key = string.IsNullOrWhiteSpace(key) ? null : key.Trim(),
            CrossSectionKey = (crossSectionKey ?? string.Empty).Trim(),
            OffsetX = (double)(dx ?? 0m),
            OffsetY = (double)(dy ?? 0m),
            From = BuildAnchoredDistance(fromAnchor, fromOffset),
            To = hasTo ? BuildAnchoredDistance(toAnchor, toOffset) : null,
        };
    }

    public void Dispose()
    {
        Disposables.Dispose();
    }
}
