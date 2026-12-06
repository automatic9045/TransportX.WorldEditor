using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using R3;
using TransportX.WorldEditor.Core.Localization;
using TransportX.WorldEditor.Core.Validation;
using TransportX.WorldEditor.ViewModels.Dock;

namespace TransportX.WorldEditor.Views.Controls;

/// <summary>
/// Interactive multi-track longitudinal <c>s</c>-axis canvas rendering Curves, Gradients,
/// Cants, Props, PropSkips, Extrusions, ExtrusionSkips, and <c>out var s</c> anchor markers.
/// </summary>
public sealed class SplineTimelineCanvas : Control
{
    private const double HeaderLabelWidth = 118.0;
    private const double RulerHeight = 24.0;
    private const double TrackRowHeight = 26.0;
    private const int TrackCount = 7;

    private static readonly Typeface UiTypeface = new("Yu Gothic UI, Meiryo, Segoe UI");

    private IDisposable? Subscriptions;
    private INotifyCollectionChanged? HookedBlocks;
    private INotifyCollectionChanged? HookedAnchors;

    public SplineTimelineCanvas()
    {
        ClipToBounds = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        RebindDataContext();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unhook();
    }

    private void RebindDataContext()
    {
        Unhook();
        if (DataContext is not TimelineToolViewModel vm)
        {
            InvalidateMeasure();
            InvalidateVisual();
            return;
        }

        HookedBlocks = vm.TimelineBlocks;
        HookedBlocks.CollectionChanged += OnCollectionChanged;

        HookedAnchors = vm.AvailableAnchors;
        HookedAnchors.CollectionChanged += OnCollectionChanged;

        CompositeDisposable d = new();
        vm.HasSelectedSpline.Subscribe(_ => RefreshLayout()).AddTo(d);
        vm.TotalCurveLength.Subscribe(_ => RefreshLayout()).AddTo(d);
        vm.ZoomPixelsPerMeter.Subscribe(_ => RefreshLayout()).AddTo(d);
        vm.SelectedTrackKind.Subscribe(_ => InvalidateVisual()).AddTo(d);
        vm.SelectedItemIndex.Subscribe(_ => InvalidateVisual()).AddTo(d);
        Subscriptions = d;

        RefreshLayout();
    }

    private void Unhook()
    {
        if (HookedBlocks is not null)
        {
            HookedBlocks.CollectionChanged -= OnCollectionChanged;
            HookedBlocks = null;
        }

        if (HookedAnchors is not null)
        {
            HookedAnchors.CollectionChanged -= OnCollectionChanged;
            HookedAnchors = null;
        }

        Subscriptions?.Dispose();
        Subscriptions = null;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshLayout();
    }

    private void RefreshLayout()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal readonly record struct TimelinePlacedBlock(
        SplineTimelineBlockItem Block,
        int TrackRow,
        int SubLane,
        Rect Bounds);

    internal readonly record struct TimelineTrackLayout(
        int TrackRow,
        double TopY,
        double Height,
        int SubLaneCount);

    internal readonly record struct TimelineCanvasLayout(
        IReadOnlyList<TimelineTrackLayout> Tracks,
        IReadOnlyList<TimelinePlacedBlock> PlacedBlocks,
        double TotalTracksHeight);

    protected override Size MeasureOverride(Size availableSize)
    {
        TimelineToolViewModel? vm = DataContext as TimelineToolViewModel;
        double totalMeters = vm?.TotalCurveLength.Value ?? 50.0;
        double ppm = vm?.ZoomPixelsPerMeter.Value ?? 6.0;
        TimelineCanvasLayout layout = ComputeLayout(
            vm?.TimelineBlocks ?? (IReadOnlyList<SplineTimelineBlockItem>)Array.Empty<SplineTimelineBlockItem>(),
            ppm);
        double width = double.Max(420.0, HeaderLabelWidth + (double.Max(20.0, totalMeters) * ppm) + 60.0);
        double height = RulerHeight + layout.TotalTracksHeight + 12.0;
        return new Size(width, height);
    }

    internal static TimelineCanvasLayout ComputeLayout(
        IReadOnlyList<SplineTimelineBlockItem> blocks,
        double pixelsPerMeter)
    {
        double ppm = double.Max(0.5, pixelsPerMeter);
        List<SplineTimelineBlockItem>[] perTrack = new List<SplineTimelineBlockItem>[TrackCount];
        for (int row = 0; row < TrackCount; row++)
        {
            perTrack[row] = new List<SplineTimelineBlockItem>();
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            SplineTimelineBlockItem block = blocks[i];
            int row = GetTrackRowIndex(block.Track);
            perTrack[row].Add(block);
        }

        List<TimelineTrackLayout> tracks = new(TrackCount);
        List<TimelinePlacedBlock> placedBlocks = new(blocks.Count);
        double currentY = RulerHeight;

        for (int row = 0; row < TrackCount; row++)
        {
            List<SplineTimelineBlockItem> trackBlocks = perTrack[row];
            trackBlocks.Sort(static (a, b) =>
            {
                int cmp = a.StartS.CompareTo(b.StartS);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            });

            List<double> subLaneRightEdges = new();
            List<(SplineTimelineBlockItem Block, int SubLane, double X0, double Width)> staged = new(trackBlocks.Count);

            foreach (SplineTimelineBlockItem block in trackBlocks)
            {
                double x0 = HeaderLabelWidth + (block.StartS * ppm);
                double x1 = HeaderLabelWidth + (block.EndS * ppm);
                double w = double.Max(12.0, x1 - x0);

                int chosenLane = -1;
                for (int laneIdx = 0; laneIdx < subLaneRightEdges.Count; laneIdx++)
                {
                    if (subLaneRightEdges[laneIdx] <= x0 + 0.5)
                    {
                        chosenLane = laneIdx;
                        subLaneRightEdges[laneIdx] = x0 + w;
                        break;
                    }
                }

                if (chosenLane < 0)
                {
                    chosenLane = subLaneRightEdges.Count;
                    subLaneRightEdges.Add(x0 + w);
                }

                staged.Add((block, chosenLane, x0, w));
            }

            int subLaneCount = int.Max(1, subLaneRightEdges.Count);
            double trackHeight = subLaneCount * TrackRowHeight;
            tracks.Add(new TimelineTrackLayout(row, currentY, trackHeight, subLaneCount));

            foreach ((SplineTimelineBlockItem block, int subLane, double x0, double w) in staged)
            {
                double y = currentY + (subLane * TrackRowHeight) + 3.0;
                double h = TrackRowHeight - 6.0;
                placedBlocks.Add(new TimelinePlacedBlock(block, row, subLane, new Rect(x0, y, w, h)));
            }

            currentY += trackHeight;
        }

        return new TimelineCanvasLayout(tracks, placedBlocks, currentY - RulerHeight);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        Rect bounds = new(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.Parse("#14171F")), bounds);

        if (DataContext is not TimelineToolViewModel vm || !vm.HasSelectedSpline.Value)
        {
            return;
        }

        double ppm = double.Max(0.5, vm.ZoomPixelsPerMeter.Value);
        double totalLen = double.Max(1.0, vm.TotalCurveLength.Value);
        TimelineCanvasLayout layout = ComputeLayout(vm.TimelineBlocks, ppm);
        double tracksBottomY = RulerHeight + layout.TotalTracksHeight;

        // Header column background
        context.FillRectangle(new SolidColorBrush(Color.Parse("#1B202B")), new Rect(0, 0, HeaderLabelWidth, bounds.Height));
        context.FillRectangle(new SolidColorBrush(Color.Parse("#1E2430")), new Rect(0, 0, bounds.Width, RulerHeight));

        // Ruler ticks
        double tickStep = DetermineMeterTickStep(ppm);
        double maxDrawMeters = double.Max(totalLen + 10.0, (bounds.Width - HeaderLabelWidth) / ppm);
        Pen tickPen = new(new SolidColorBrush(Color.Parse("#445066")), 1.0);
        Pen gridPen = new(new SolidColorBrush(Color.Parse("#232A36")), 1.0);

        for (double m = 0.0; m <= maxDrawMeters; m += tickStep)
        {
            double x = HeaderLabelWidth + (m * ppm);
            if (bounds.Width < x)
            {
                break;
            }

            context.DrawLine(tickPen, new Point(x, RulerHeight - 7.0), new Point(x, RulerHeight));
            context.DrawLine(gridPen, new Point(x, RulerHeight), new Point(x, tracksBottomY));
            FormattedText txt = CreateText($"{m:0.#}m", 10.5, Color.Parse("#AEB8C8"));
            context.DrawText(txt, new Point(x + 2.0, 4.0));
        }

        // End of spline marker
        double endX = HeaderLabelWidth + (totalLen * ppm);
        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#E5A93B")), 1.5),
            new Point(endX, RulerHeight),
            new Point(endX, tracksBottomY));

        // Track lanes & headers
        SolidColorBrush evenRow = new(Color.Parse("#171B24"));
        SolidColorBrush oddRow = new(Color.Parse("#1A1F29"));
        Pen rowBorder = new(new SolidColorBrush(Color.Parse("#262D3B")), 1.0);
        Pen subLanePen = new(new SolidColorBrush(Color.Parse("#2B3445")), 1.0, new DashStyle([3.0, 3.0], 0.0));

        foreach (TimelineTrackLayout track in layout.Tracks)
        {
            double y = track.TopY;
            Rect trackRect = new(HeaderLabelWidth, y, double.Max(0.0, bounds.Width - HeaderLabelWidth), track.Height);
            context.FillRectangle(track.TrackRow % 2 == 0 ? evenRow : oddRow, trackRect);

            for (int lane = 1; lane < track.SubLaneCount; lane++)
            {
                double subY = y + (lane * TrackRowHeight);
                context.DrawLine(subLanePen, new Point(HeaderLabelWidth, subY), new Point(bounds.Width, subY));
            }

            context.DrawLine(rowBorder, new Point(0, y + track.Height), new Point(bounds.Width, y + track.Height));

            string baseLabel = GetTrackLabel(track.TrackRow);
            string headerLabel = 1 < track.SubLaneCount ? $"{baseLabel} (×{track.SubLaneCount})" : baseLabel;
            Color labelColor = 1 < track.SubLaneCount ? Color.Parse("#F5C86B") : Color.Parse("#CFD7E6");
            FormattedText headerText = CreateText(headerLabel, 11.5, labelColor);
            context.DrawText(headerText, new Point(8.0, y + 5.0));
        }

        context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#364155")), 1.0),
            new Point(HeaderLabelWidth, 0),
            new Point(HeaderLabelWidth, bounds.Height));

        // Blocks across all 7 tracks (separated into sub-lanes when overlapping)
        Pen selectedPen = new(new SolidColorBrush(Color.Parse("#FFD94A")), 2.0);
        Pen unresolvedPen = new(new SolidColorBrush(Color.Parse("#FF5555")), 1.8);
        Pen normalPen = new(new SolidColorBrush(Color.Parse("#8AA0B8")), 1.0);

        foreach (TimelinePlacedBlock placed in layout.PlacedBlocks)
        {
            SplineTimelineBlockItem block = placed.Block;
            Rect blockRect = placed.Bounds;
            bool isSelected = vm.SelectedTrackKind.Value == block.Track && vm.SelectedItemIndex.Value == block.Index;
            IBrush fill = GetTrackFill(block.Track, isSelected);
            Pen stroke = block.HasUnresolvedAnchor ? unresolvedPen : (isSelected ? selectedPen : normalPen);

            context.DrawRectangle(fill, stroke, blockRect, 3.0, 3.0);

            using (context.PushClip(blockRect))
            {
                FormattedText blockTxt = CreateText(block.Label, 11.0, Colors.White);
                context.DrawText(blockTxt, new Point(blockRect.X + 4.0, blockRect.Y + 2.0));
            }
        }

        // Anchor vertical dashed markers
        Pen anchorPen = new(new SolidColorBrush(Color.Parse("#5CE1E6")), 1.2, new DashStyle([4.0, 3.0], 0.0));
        foreach (ResolvedAnchorInfo anchor in vm.AvailableAnchors)
        {
            double ax = HeaderLabelWidth + (anchor.ResolvedS * ppm);
            context.DrawLine(anchorPen, new Point(ax, RulerHeight), new Point(ax, tracksBottomY));

            FormattedText anchorTag = CreateText($"@{anchor.AnchorId}", 10.0, Color.Parse("#5CE1E6"));
            Rect pillRect = new(ax + 2.0, RulerHeight + 1.0, anchorTag.Width + 6.0, 14.0);
            context.FillRectangle(new SolidColorBrush(Color.Parse("#D0142430")), pillRect, 2.0f);
            context.DrawText(anchorTag, new Point(ax + 5.0, RulerHeight + 1.0));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (DataContext is not TimelineToolViewModel vm || !vm.HasSelectedSpline.Value)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        if (pos.X < HeaderLabelWidth || pos.Y < RulerHeight)
        {
            return;
        }

        double ppm = double.Max(0.5, vm.ZoomPixelsPerMeter.Value);
        TimelineCanvasLayout layout = ComputeLayout(vm.TimelineBlocks, ppm);

        SplineTimelineBlockItem? bestMatch = null;
        double bestWidth = double.MaxValue;
        foreach (TimelinePlacedBlock placed in layout.PlacedBlocks)
        {
            if (placed.Bounds.Contains(pos) && placed.Bounds.Width < bestWidth)
            {
                bestWidth = placed.Bounds.Width;
                bestMatch = placed.Block;
            }
        }

        if (bestMatch is not null)
        {
            vm.SelectTrackItem(bestMatch.Track, bestMatch.Index);
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (DataContext is TimelineToolViewModel vm && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            double factor = 0.0 < e.Delta.Y ? 1.15 : (1.0 / 1.15);
            vm.ZoomPixelsPerMeter.Value = double.Clamp(vm.ZoomPixelsPerMeter.Value * factor, 1.0, 48.0);
            e.Handled = true;
        }
    }

    private static double DetermineMeterTickStep(double ppm)
    {
        if (ppm < 2.0)
        {
            return 50.0;
        }

        if (ppm < 5.0)
        {
            return 20.0;
        }

        if (ppm < 12.0)
        {
            return 10.0;
        }

        return 5.0;
    }

    private static int GetTrackRowIndex(SplineTimelineTrackKind track)
    {
        return track switch
        {
            SplineTimelineTrackKind.Curves => 0,
            SplineTimelineTrackKind.Gradients => 1,
            SplineTimelineTrackKind.Cants => 2,
            SplineTimelineTrackKind.Props => 3,
            SplineTimelineTrackKind.PropSkips => 4,
            SplineTimelineTrackKind.Extrusions => 5,
            SplineTimelineTrackKind.ExtrusionSkips => 6,
            _ => 0,
        };
    }

    private static string GetTrackLabel(int row)
    {
        return EditorDisplayLabels.GetSplineTrackLabel(row);
    }

    private static IBrush GetTrackFill(SplineTimelineTrackKind track, bool selected)
    {
        string hex = (track, selected) switch
        {
            (SplineTimelineTrackKind.Curves, false) => "#2D5F8E",
            (SplineTimelineTrackKind.Curves, true) => "#3D7FC0",
            (SplineTimelineTrackKind.Gradients, false) => "#2E7359",
            (SplineTimelineTrackKind.Gradients, true) => "#3E9977",
            (SplineTimelineTrackKind.Cants, false) => "#64488A",
            (SplineTimelineTrackKind.Cants, true) => "#845FB8",
            (SplineTimelineTrackKind.Props, false) => "#946222",
            (SplineTimelineTrackKind.Props, true) => "#C2822E",
            (SplineTimelineTrackKind.PropSkips, false) => "#8A3636",
            (SplineTimelineTrackKind.PropSkips, true) => "#B54646",
            (SplineTimelineTrackKind.Extrusions, false) => "#2C6B7A",
            (SplineTimelineTrackKind.Extrusions, true) => "#3C8FA3",
            (SplineTimelineTrackKind.ExtrusionSkips, false) => "#82405A",
            (SplineTimelineTrackKind.ExtrusionSkips, true) => "#AC5477",
            _ => "#3B4A61",
        };
        return new SolidColorBrush(Color.Parse(hex));
    }

    private static FormattedText CreateText(string text, double size, Color color)
    {
        return new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            UiTypeface,
            size,
            new SolidColorBrush(color));
    }
}
