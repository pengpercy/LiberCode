using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    // A receipt lives only for one isolated physical wheel animation and its
    // existing deferred page callback. Other navigation, passive geometry
    // or offsets retire it, including before the callback can consume it.
    private sealed record AdaptiveEarlierWheel(MainWindowViewModel Workspace, ThreadRecord Thread,
        ProjectOption Project, ChatTurnViewModel Leading, ChatTurnRecord LeadingRecord,
        ChatTurnViewModel Trailing, ChatTurnRecord TrailingRecord, int Count,
        long Visit, int Revision, Size Extent, Size Viewport, double Maximum, double Start, long Stamp)
    {
        internal double LastOffset { get; set; } = Start;
        internal bool WritingOffset { get; set; }
        internal double? Reach { get; set; }
    }
    private AdaptiveEarlierWheel? _adaptiveEarlierWheel;

    private bool IsPlainEarlierWheelSource(object? sender, object? source) =>
        ReferenceEquals(sender, MessageScroll) && source is Visual visual &&
        (ReferenceEquals(visual, MessageScroll) || MessageScroll.IsVisualAncestorOf(visual)) &&
        !visual.GetSelfAndVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, MessageScroll))
            .Any(ancestor => ancestor is ScrollViewer or ScrollBar);

    private static bool IsOrdinaryAdaptiveHistoryOwner(MainWindowViewModel workspace, ThreadRecord thread, ProjectOption project) =>
        !workspace.IsImportedPreview && !workspace.IsScheduledWorker && !workspace.IsViewingNativeAgent &&
        !workspace.HasParentAgent &&
        thread.DeviceLabel == Environment.MachineName && thread.InteractionMode == InteractionMode.Default &&
        thread.ImportedConversation is null && thread.LocalSideChatParentId is null &&
        !thread.IsBorrowedWorktree && thread.ForkedFrom is null &&
        project.Id == thread.ProjectId && !project.IsRemote && !project.IsArchived;

    private void BeginAdaptiveEarlierWheel(long visit, int revision)
    {
        if (!OwnsViewport(visit) || _workspace is not { HasEarlierHistory: true, HasNewerHistory: false,
                ActiveThread: { } thread, ActiveTurns.Count: > 0 } workspace ||
            workspace.Projects.Where(project => project.Id == thread.ProjectId).Take(2).ToArray() is not [var project] ||
            !IsOrdinaryAdaptiveHistoryOwner(workspace, thread, project))
            return;

        var extent = MessageScroll.Extent;
        var viewport = MessageScroll.Viewport;
        var maximum = MessageScroll.ScrollBarMaximum.Y;
        var start = MessageScroll.Offset.Y;
        if (!double.IsFinite(start) || !double.IsFinite(maximum) || start <= 0 || maximum <= 0 || start > maximum ||
            !double.IsFinite(extent.Width) || !double.IsFinite(extent.Height) || extent.Height <= 0 ||
            !double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) || viewport.Height <= 0)
            return;
        var leading = workspace.ActiveTurns[0];
        var trailing = workspace.ActiveTurns[^1];
        _adaptiveEarlierWheel = new(workspace, thread, project, leading, leading.Record, trailing, trailing.Record,
            workspace.ActiveTurns.Count, visit, revision, extent, viewport, maximum, start, Stopwatch.GetTimestamp());
        MessageScroll.PropertyChanged += ObserveAdaptiveEarlierWheel;
    }

    private bool OwnsAdaptiveEarlierWheel(AdaptiveEarlierWheel motion)
    {
        var current = _workspace;
        return ReferenceEquals(_adaptiveEarlierWheel, motion) && ReferenceEquals(current, motion.Workspace) &&
            OwnsViewport(motion.Visit) && _scrollRevision == motion.Revision &&
            current is { HasEarlierHistory: true, HasNewerHistory: false } &&
            ReferenceEquals(current.ActiveThread, motion.Thread) &&
            current.Projects.Where(project => project.Id == motion.Thread.ProjectId).Take(2).ToArray() is [var project] &&
            ReferenceEquals(project, motion.Project) &&
            IsOrdinaryAdaptiveHistoryOwner(current, motion.Thread, motion.Project) &&
            current.ActiveTurns.Count == motion.Count &&
            ReferenceEquals(current.ActiveTurns[0], motion.Leading) &&
            ReferenceEquals(motion.Leading.Record, motion.LeadingRecord) &&
            ReferenceEquals(current.ActiveTurns[^1], motion.Trailing) &&
            ReferenceEquals(motion.Trailing.Record, motion.TrailingRecord) &&
            _jumpIndex is null && _workDisclosureAnchor is null &&
            SameAdaptiveGeometry(MessageScroll.Extent, motion.Extent) &&
            SameAdaptiveGeometry(MessageScroll.Viewport, motion.Viewport) &&
            Math.Abs(MessageScroll.ScrollBarMaximum.Y - motion.Maximum) <= .5;
    }

    // The .5 pixel tolerance is the same measured native geometry bound as
    // ordinary deferred scrolling. Any departure beyond it retires proof,
    // even when a later layout restores the original dimensions (ABA).
    private static bool SameAdaptiveGeometry(Size current, Size original) =>
        Math.Abs(current.Width - original.Width) <= .5 && Math.Abs(current.Height - original.Height) <= .5;

    private void ObserveAdaptiveEarlierWheel(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (_adaptiveEarlierWheel is not { } motion ||
            args.Property != ScrollViewer.OffsetProperty && args.Property != ScrollViewer.ExtentProperty &&
                args.Property != ScrollViewer.ViewportProperty) return;
        if (!OwnsAdaptiveEarlierWheel(motion))
        {
            RetireAdaptiveEarlierWheel(motion);
            return;
        }
        if (args.Property != ScrollViewer.OffsetProperty) return;
        var offset = MessageScroll.Offset.Y;
        if (!motion.WritingOffset || !double.IsFinite(offset) || offset > motion.LastOffset)
            RetireAdaptiveEarlierWheel(motion);
        else motion.LastOffset = offset;
    }

    private void SetMeasuredAnimationOffset(double offset, int revision)
    {
        if (_adaptiveEarlierWheel is not { } motion || motion.Revision != revision)
        {
            SetScrollOffset(offset);
            return;
        }
        if (!OwnsAdaptiveEarlierWheel(motion) || MessageScroll.Offset.Y != motion.LastOffset)
        {
            RetireAdaptiveEarlierWheel(motion);
            SetScrollOffset(offset);
            return;
        }
        motion.WritingOffset = true;
        try { SetScrollOffset(offset); }
        finally { motion.WritingOffset = false; }
        if (!OwnsAdaptiveEarlierWheel(motion) || MessageScroll.Offset.Y != motion.LastOffset)
            RetireAdaptiveEarlierWheel(motion);
    }

    private AdaptiveEarlierWheel? FinishAdaptiveEarlierWheel()
    {
        if (_adaptiveEarlierWheel is not { } motion) return null;
        if (!OwnsAdaptiveEarlierWheel(motion) || MessageScroll.Offset.Y != motion.LastOffset ||
            !TimelineAdaptiveHistoryReach.TryMeasureUpward(motion.Start, motion.LastOffset, motion.Viewport.Height,
                motion.Maximum, Stopwatch.GetElapsedTime(motion.Stamp).TotalMilliseconds, out var reach))
        {
            RetireAdaptiveEarlierWheel(motion);
            return null;
        }
        motion.Reach = reach;
        return motion;
    }

    private bool CanUseAdaptiveEarlierWheel(AdaptiveEarlierWheel motion) =>
        motion.Reach is { } reach && OwnsAdaptiveEarlierWheel(motion) &&
        MessageScroll.Offset.Y == motion.LastOffset && motion.LastOffset > 0 && motion.LastOffset <= reach;

    private void RetireAdaptiveEarlierWheel(AdaptiveEarlierWheel? expected = null)
    {
        if (_adaptiveEarlierWheel is null || expected is not null && !ReferenceEquals(_adaptiveEarlierWheel, expected))
            return;
        _adaptiveEarlierWheel = null;
        MessageScroll.PropertyChanged -= ObserveAdaptiveEarlierWheel;
    }
}
