using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record VirtualPrActivityRestore(MainWindowViewModel Owner, PullRequestItemViewModel Row,
        MainWindowViewModel.PullRequestReadingScope Scope, long Visit, TopLevel Top,
        PullRequestActivityEvent[] Events, MainWindowViewModel.PullRequestActivityAnchor? Anchor)
    {
        public bool Posted { get; set; }
        public int Attempts { get; set; }
    }

    private VirtualPrActivityRestore? _virtualPrActivityRestore;
    private long? _virtualPrActivityVisit;
    private TopLevel? _virtualPrActivityTop;
    private bool _virtualPrActivityUserInput;
    private bool _virtualPrActivityCapture;
    private bool _virtualPrActivityCapturePosted;
    private (MainWindowViewModel Owner, PullRequestItemViewModel Row, MainWindowViewModel.PullRequestReadingScope Scope,
        long Visit, TopLevel Top)? _virtualPrActivityEarlyInput;

    private bool TryVirtualPrActivityRoster(MainWindowViewModel owner, out PullRequestActivityEvent[] events)
    {
        events = [];
        if (!owner.IsVirtualPrActivityTimeline || !InspectorPullRequestScroll.IsArrangeValid ||
            !PrActivityTimelineRows.IsEffectivelyVisible || !PrActivityTimelineRows.IsArrangeValid ||
            PrActivityTimelineRows.ItemsPanelRoot is not VirtualizingStackPanel { IsArrangeValid: true } ||
            PrActivityTimelineRows.ItemsSource is not IEnumerable<PullRequestActivityTimelineSection> items)
            return false;
        var sections = items.ToArray();
        if (sections.Any(section => section.Events.Count != 1)) return false;
        events = sections.Select(section => section.Events[0]).ToArray();
        return events.SequenceEqual(owner.VisiblePrActivityTimeline.SelectMany(section => section.Events),
            ReferenceEqualityComparer.Instance);
    }

    private bool OwnsVirtualPrActivityRestore(VirtualPrActivityRestore restore) =>
        ReferenceEquals(restore, _virtualPrActivityRestore) && ReferenceEquals(restore.Owner, _workspace) &&
        ReferenceEquals(DataContext, restore.Owner) && ReferenceEquals(restore.Row, restore.Owner.SelectedPullRequest) &&
        restore.Owner.ComposerDraftVisit == restore.Visit && restore.Owner.CurrentPullRequestReadingScope == restore.Scope &&
        !_pullRequestReadingRestored && !restore.Owner.IsOverlayOpen && !restore.Owner.IsSettingsOpen && this.IsAttachedToVisualTree() &&
        ReferenceEquals(TopLevel.GetTopLevel(this), restore.Top) && InspectorPullRequestScroll.IsEffectivelyVisible &&
        TryVirtualPrActivityRoster(restore.Owner, out var current) && current.SequenceEqual(restore.Events, ReferenceEqualityComparer.Instance);

    private void CancelVirtualPrActivityRestore(object? source)
    {
        if (source is not Visual visual || !InspectorPullRequestScroll.IsVisualAncestorOf(visual) &&
            !ReferenceEquals(visual, InspectorPullRequestScroll) || _workspace is not { } owner ||
            !owner.IsVirtualPrActivityTimeline || !owner.IsPrActivitySubTab ||
            owner.SelectedPullRequest is not { } row || owner.CurrentPullRequestReadingScope is not { } scope ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        // Actual user navigation wins over any queued passive repair. A new
        // scope can receive input just before its first LayoutUpdated turn.
        if (!ReferenceEquals(_pullRequestReadingOwner, owner) || _visiblePullRequestReadingScope != scope ||
            !ReferenceEquals(_pullRequestReadingRow, row) || _virtualPrActivityVisit != owner.ComposerDraftVisit ||
            !ReferenceEquals(_virtualPrActivityTop, top))
        {
            _virtualPrActivityEarlyInput = (owner, row, scope, owner.ComposerDraftVisit, top);
            return;
        }
        _virtualPrActivityRestore = null;
        _pullRequestReadingRestored = true;
        _virtualPrActivityUserInput = true;
    }

    private bool ConsumeVirtualPrActivityEarlyInput(MainWindowViewModel? owner,
        PullRequestItemViewModel? row, MainWindowViewModel.PullRequestReadingScope? scope, long? visit, TopLevel? top)
    {
        var input = _virtualPrActivityEarlyInput;
        _virtualPrActivityEarlyInput = null;
        return input is { } value && ReferenceEquals(value.Owner, owner) && ReferenceEquals(value.Row, row) &&
            value.Scope == scope && value.Visit == visit && ReferenceEquals(value.Top, top);
    }

    private void RestoreVirtualPrActivityOffset(MainWindowViewModel owner,
        MainWindowViewModel.PullRequestReadingScope scope, PullRequestItemViewModel? row)
    {
        if (row is null || TopLevel.GetTopLevel(this) is not { } top ||
            !TryVirtualPrActivityRoster(owner, out var events)) return;
        if (_pullRequestReadingRestored)
        {
            if (_virtualPrActivityCapture && RememberVirtualPrActivityOffset(owner, scope, events))
                _virtualPrActivityCapture = false;
            return;
        }
        if (_virtualPrActivityRestore is null)
            _virtualPrActivityRestore = new(owner, row, scope, owner.ComposerDraftVisit, top, events,
                owner.VirtualPrActivityAnchor(scope));
        if (_virtualPrActivityRestore is not { } restore) return;
        if (!OwnsVirtualPrActivityRestore(restore) || restore.Posted || restore.Attempts >= 12) return;
        restore.Posted = true;
        Dispatcher.UIThread.Post(() =>
        {
            restore.Posted = false;
            if (!OwnsVirtualPrActivityRestore(restore)) return;
            restore.Attempts++;
            var scroll = InspectorPullRequestScroll;
            var maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            if (restore.Anchor is not { } anchor)
            {
                if (scroll.Offset.Y != 0) scroll.Offset = new Vector(scroll.Offset.X, 0);
                Complete();
                return;
            }
            var index = Array.FindIndex(restore.Events, item => item.Id == anchor.EventId);
            if (index < 0) return;
            var target = VirtualPrActivityEventAt(index, restore.Events[index]);
            if (target is null || target.TranslatePoint(default, scroll) is not { } point)
            {
                // Avalonia's virtual panel realizes the exact current item, not
                // a synthetic clone of a previous PR row or a guessed index.
                PrActivityTimelineRows.ScrollIntoView(index);
                return;
            }
            var corrected = Math.Clamp(scroll.Offset.Y + point.Y - anchor.Y, 0, maximum);
            if (Math.Abs(corrected - scroll.Offset.Y) > 0.5)
            {
                scroll.Offset = new Vector(scroll.Offset.X, corrected);
                return;
            }
            if (point.Y < scroll.Viewport.Height && point.Y + target.Bounds.Height > 0) Complete();

            void Complete()
            {
                if (!OwnsVirtualPrActivityRestore(restore)) return;
                _virtualPrActivityRestore = null;
                _pullRequestReadingRestored = true;
            }
        }, DispatcherPriority.Background);
    }

    private StackPanel? VirtualPrActivityEventAt(int index, PullRequestActivityEvent expected)
    {
        if (PrActivityTimelineRows.ContainerFromIndex(index) is not { IsArrangeValid: true, IsEffectivelyVisible: true } container) return null;
        return container.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(panel =>
            panel.Name == "PrActivityTimelineEvent" && panel.IsEffectivelyVisible && panel.IsArrangeValid && panel.Bounds.Height > 0 &&
            ReferenceEquals(panel.DataContext, expected));
    }

    private void QueueVirtualPrActivityCapture(MainWindowViewModel owner, MainWindowViewModel.PullRequestReadingScope scope)
    {
        _virtualPrActivityCapture = true;
        if (_virtualPrActivityCapturePosted) return;
        _virtualPrActivityCapturePosted = true;
        var row = owner.SelectedPullRequest;
        var visit = owner.ComposerDraftVisit;
        var top = TopLevel.GetTopLevel(this);
        Dispatcher.UIThread.Post(() =>
        {
            _virtualPrActivityCapturePosted = false;
            if (!_virtualPrActivityCapture || !ReferenceEquals(owner, _workspace) ||
                !ReferenceEquals(row, owner.SelectedPullRequest) || owner.ComposerDraftVisit != visit ||
                !ReferenceEquals(top, TopLevel.GetTopLevel(this)) || owner.CurrentPullRequestReadingScope != scope ||
                !TryVirtualPrActivityRoster(owner, out var events)) return;
            if (RememberVirtualPrActivityOffset(owner, scope, events)) _virtualPrActivityCapture = false;
        }, DispatcherPriority.Background);
    }

    private bool RememberVirtualPrActivityOffset(MainWindowViewModel owner,
        MainWindowViewModel.PullRequestReadingScope scope, PullRequestActivityEvent[] events)
    {
        var scroll = InspectorPullRequestScroll;
        if (!ReferenceEquals(owner, _workspace) || owner.CurrentPullRequestReadingScope != scope ||
            !ReferenceEquals(_pullRequestReadingRow, owner.SelectedPullRequest) ||
            _virtualPrActivityVisit != owner.ComposerDraftVisit || !ReferenceEquals(_virtualPrActivityTop, TopLevel.GetTopLevel(this)) ||
            !_pullRequestReadingRestored || owner.IsOverlayOpen || owner.IsSettingsOpen || !scroll.IsEffectivelyVisible ||
            !scroll.IsArrangeValid || !PrActivityTimelineRows.IsArrangeValid || scroll.Viewport.Height <= 0 ||
            PrActivityTimelineRows.ItemsPanelRoot is not VirtualizingStackPanel { IsArrangeValid: true } panel) return false;
        if (scroll.Offset.Y <= 0.5)
        {
            owner.RememberVirtualPrActivityAnchor(scope, null);
            return true;
        }
        var first = Math.Max(0, panel.FirstRealizedIndex);
        var last = Math.Min(events.Length - 1, panel.LastRealizedIndex);
        for (var index = first; index <= last; index++)
        {
            if (VirtualPrActivityEventAt(index, events[index]) is not { } row ||
                row.TranslatePoint(default, scroll) is not { } location || location.Y >= scroll.Viewport.Height ||
                location.Y + row.Bounds.Height <= 0) continue;
            owner.RememberVirtualPrActivityAnchor(scope, new(events[index].Id, location.Y));
            return true;
        }
        return false;
    }
}
