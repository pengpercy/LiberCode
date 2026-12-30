using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _pullRequestReadingOwner;
    private MainWindowViewModel.PullRequestReadingScope? _visiblePullRequestReadingScope;
    private bool _pullRequestReadingRestored;
    private PullRequestItemViewModel? _pullRequestReadingRow;
    private bool _closedActivityGroupReset;
    private (Button Button, PullRequestActivityCommentGroup Group)? _activityDisclosurePress;
    private long _activityDisclosureGesture;

    // A recycled content template must not reinterpret a pointer/key release
    // from the old selected PR as consent to open the newly selected group.
    private void WirePrActivityDisclosureInput()
    {
        AddHandler(InputElement.PointerPressedEvent, (_, args) => CancelVirtualPrActivityRestore(args.Source),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerWheelChangedEvent, (_, args) => CancelVirtualPrActivityRestore(args.Source),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, args) => CancelVirtualPrActivityRestore(args.Source),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerPressedEvent, (_, args) => CaptureActivityDisclosure(args.Source),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space) CaptureActivityDisclosure(args.Source);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.PointerReleasedEvent, (_, _) => RetireActivityDisclosureAfterInput(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(InputElement.KeyUpEvent, (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space) RetireActivityDisclosureAfterInput();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void CaptureActivityDisclosure(object? source)
    {
        ++_activityDisclosureGesture;
        var button = source is Visual visual
            ? (visual as Button ?? visual.GetVisualAncestors().OfType<Button>().FirstOrDefault())
            : null;
        _activityDisclosurePress = button is { DataContext: PullRequestActivityCommentGroup group }
            ? (button, group) : null;
    }

    private void RetireActivityDisclosureAfterInput()
    {
        var gesture = _activityDisclosureGesture;
        Dispatcher.UIThread.Post(() =>
        {
            if (gesture == _activityDisclosureGesture) _activityDisclosurePress = null;
        }, DispatcherPriority.Background);
    }

    private sealed record IssueCommentIntent(Window Window, MainWindowViewModel Owner,
        MainWindowViewModel.PullRequestIssueCommentScope Scope)
    {
        public CancellationTokenSource? Running { get; set; }
    }
    private IssueCommentIntent? _issueCommentIntent;
    private bool _issueCommentWakePosted;

    internal bool TryRevealLoadedIssueComment(MarkdownBody origin, Uri uri)
    {
        var scroll = InspectorPullRequestScroll;
        if (!scroll.IsEffectivelyVisible || !scroll.IsVisualAncestorOf(origin) || _workspace is not { } owner ||
            TopLevel.GetTopLevel(this) is not Window window) return false;
        if (owner.LoadedIssueComment(uri) is { } loaded)
        {
            RetireIssueCommentIntent();
            return RevealMountedIssueComment(loaded);
        }
        if (owner.CaptureMissingIssueCommentScope(uri) is not { } scope) return false;
        if (_issueCommentIntent is { } pending && ReferenceEquals(pending.Owner, owner) && pending.Scope == scope)
            return true;
        RetireIssueCommentIntent();
        _issueCommentIntent = new(window, owner, scope);
        PostIssueCommentWake();
        return true;
    }

    private void RetireIssueCommentIntent()
    {
        var pending = _issueCommentIntent;
        _issueCommentIntent = null;
        pending?.Running?.Cancel();
    }

    private bool OwnsIssueCommentIntent(IssueCommentIntent intent) =>
        ReferenceEquals(intent, _issueCommentIntent) && ReferenceEquals(intent.Owner, _workspace) &&
        this.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(this), intent.Window) &&
        intent.Owner.OwnsIssueCommentScope(intent.Scope);
    private bool IssueCommentSurfaceForeground(IssueCommentIntent intent) =>
        intent.Owner.IsConversationWindowForeground && !intent.Owner.IsOverlayOpen && !intent.Owner.IsSettingsOpen &&
        InspectorPullRequestScroll.IsEffectivelyVisible;

    private void PostIssueCommentWake()
    {
        if (_issueCommentIntent is not { } intent) return;
        if (!OwnsIssueCommentIntent(intent) ||
            intent.Running is not null && !IssueCommentSurfaceForeground(intent))
        {
            RetireIssueCommentIntent();
            return;
        }
        if (intent.Running is not null || _issueCommentWakePosted || !IssueCommentSurfaceForeground(intent)) return;
        _issueCommentWakePosted = true;
        Dispatcher.UIThread.Post(StartIssueCommentWake, DispatcherPriority.Background);
    }

    private async void StartIssueCommentWake()
    {
        _issueCommentWakePosted = false;
        if (_issueCommentIntent is not { Running: null } intent) return;
        if (!OwnsIssueCommentIntent(intent)) { RetireIssueCommentIntent(); return; }
        if (!IssueCommentSurfaceForeground(intent)) return;
        using var stop = new CancellationTokenSource();
        intent.Running = stop;
        var window = intent.Window;
        var startingFocus = window.FocusManager?.GetFocusedElement();
        var superseded = false;
        void NewKey(object? _, KeyEventArgs args) => superseded = true;
        void NewPointer(object? _, PointerPressedEventArgs args) => superseded = true;
        void NewFocus(object? _, FocusChangedEventArgs args)
        {
            if (!ReferenceEquals(args.Source, startingFocus)) superseded = true;
        }
        window.AddHandler(InputElement.KeyDownEvent, NewKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, NewPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.GotFocusEvent, NewFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            var comment = await intent.Owner.FetchIssueCommentForRevealAsync(intent.Scope, stop.Token);
            if (comment is null || !OwnsIssueCommentIntent(intent) || !IssueCommentSurfaceForeground(intent) ||
                !intent.Owner.PublishOwnedIssueComment(intent.Scope, comment)) return;
            // Wait for the real bound row to mount. Recheck the same intent and foreground before focusing.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!superseded && ReferenceEquals(window.FocusManager?.GetFocusedElement(), startingFocus) &&
                    OwnsIssueCommentIntent(intent) && IssueCommentSurfaceForeground(intent))
                    RevealMountedIssueComment(comment);
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        finally
        {
            window.RemoveHandler(InputElement.KeyDownEvent, NewKey);
            window.RemoveHandler(InputElement.PointerPressedEvent, NewPointer);
            window.RemoveHandler(InputElement.GotFocusEvent, NewFocus);
            if (ReferenceEquals(_issueCommentIntent, intent)) _issueCommentIntent = null;
        }
    }

    private bool RevealMountedIssueComment(PullRequestCommentItem comment)
    {
        var scroll = InspectorPullRequestScroll;
        // Never focus a hidden copy or expand a collapsed section merely
        // because its URL was encountered. An explicitly clicked local link
        // may focus the visible comment disclosure without opening a browser.
        var target = scroll.GetVisualDescendants().OfType<MarkdownBody>().FirstOrDefault(body =>
            body.IsEffectivelyVisible && ReferenceEquals(body.DataContext, comment));
        if (target is null)
        {
            if (_workspace is { PrActivityCommentGroup: { IsExpanded: false } group } owner &&
                owner.OwnsPrActivityCommentGroup(group) && group.Row.Comments.Any(item => ReferenceEquals(item, comment)))
            {
                // Explicitly clicked, loaded local anchor only; do not expand
                // the group or fall through to an unrelated hidden Summary.
                var disclosure = scroll.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Name == "PrActivityGroupDisclosureButton" && button.IsEffectivelyVisible &&
                    button.IsEffectivelyEnabled && ReferenceEquals(button.DataContext, group));
                if (disclosure is null || !disclosure.Focus(NavigationMethod.Tab)) return false;
                disclosure.BringIntoView();
                return true;
            }
            return scroll.GetVisualDescendants().OfType<PullRequestSummaryCommentView>()
                .Any(row => row.TryFocusCollapsedComment(comment));
        }
        if (!target.Focus(NavigationMethod.Tab)) return false;
        target.BringIntoView(new Rect(0, 0, target.Bounds.Width, Math.Min(target.Bounds.Height, scroll.Viewport.Height)));
        return true;
    }

    private void TogglePrActivityCommentDisclosure(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: PullRequestActivityCommentGroup group } button ||
            !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
            !this.IsAttachedToVisualTree() || !InspectorPullRequestScroll.IsVisualAncestorOf(button) ||
            _workspace is not { } owner || !ReferenceEquals(DataContext, owner))
            return;
        if (owner.IsOverlayOpen || owner.IsSettingsOpen ||
            _activityDisclosurePress is { } press &&
            (!ReferenceEquals(press.Button, button) || !ReferenceEquals(press.Group, group)))
            return;
        if (owner.TogglePrActivityCommentGroup(group)) args.Handled = true;
    }

    private void RestorePullRequestReadingOffset(object? sender, EventArgs args)
    {
        PostIssueCommentWake();
        var scroll = InspectorPullRequestScroll;
        var scope = _workspace?.CurrentPullRequestReadingScope;
        var row = _workspace?.SelectedPullRequest;
        var visit = _workspace?.ComposerDraftVisit;
        var top = TopLevel.GetTopLevel(this);
        if (!ReferenceEquals(_pullRequestReadingOwner, _workspace) || _visiblePullRequestReadingScope != scope ||
            (scope?.ActivityGroupSignature is not null || scope?.ActivityTimelineSignature is not null) &&
            !ReferenceEquals(_pullRequestReadingRow, row) ||
            _workspace?.IsVirtualPrActivityTimeline == true &&
            (_virtualPrActivityVisit != visit || !ReferenceEquals(_virtualPrActivityTop, top)))
        {
            _pullRequestReadingOwner = _workspace;
            _visiblePullRequestReadingScope = scope;
            _pullRequestReadingRow = row;
            _pullRequestReadingRestored = false;
            _closedActivityGroupReset = false;
            _virtualPrActivityRestore = null;
            _virtualPrActivityVisit = visit;
            _virtualPrActivityTop = top;
            _virtualPrActivityUserInput = ConsumeVirtualPrActivityEarlyInput(_workspace, row, scope, visit, top);
            if (_virtualPrActivityUserInput) _pullRequestReadingRestored = true;
            _virtualPrActivityCapture = false;
        }

        if (scope is null || !scroll.IsEffectivelyVisible ||
            _workspace is not { } owner || scroll.Viewport.Height <= 0) return;

        if (scope.Value.ActivityGroupSignature is not null && owner.PrActivityCommentGroup is { } group)
        {
            if (!group.IsExpanded)
            {
                // A closed group has no body reading position. Keep the old
                // expanded offset untouched until its exact rows mount again.
                _pullRequestReadingRestored = false;
                if (!_closedActivityGroupReset)
                {
                    _closedActivityGroupReset = true;
                    if (scroll.Offset.Y != 0) scroll.Offset = new Vector(scroll.Offset.X, 0);
                }
                return;
            }
            _closedActivityGroupReset = false;
            if (!_pullRequestReadingRestored)
            {
                var mounted = PrActivityCommentRows.GetVisualDescendants().OfType<MarkdownBody>()
                    .Where(body => body.IsEffectivelyVisible && body.Bounds.Height > 0 &&
                        body.DataContext is PullRequestCommentItem item &&
                        group.Row.Comments.Any(comment => ReferenceEquals(comment, item))).ToArray();
                if (mounted.Length != group.Row.Comments.Count) return;
            }
        }

        if (scope.Value.ActivityTimelineSignature is not null && owner.IsVirtualPrActivityTimeline)
        {
            RestoreVirtualPrActivityOffset(owner, scope.Value, row);
            return;
        }

        if (!_pullRequestReadingRestored && scope.Value.ActivityTimelineSignature is not null)
        {
            // The flat fallback has different geometry. Restore a typed
            // timeline only after that exact current event roster is mounted.
            var expected = owner.VisiblePrActivityTimeline.SelectMany(section => section.Events).ToArray();
            var mounted = PrActivityTimelineRows.GetVisualDescendants().OfType<StackPanel>()
                .Where(row => row.Name == "PrActivityTimelineEvent" && row.IsEffectivelyVisible &&
                    row.Bounds.Height > 0 && row.DataContext is PullRequestActivityEvent)
                .Select(row => (PullRequestActivityEvent)row.DataContext!).ToArray();
            if (expected.Length == 0 || !mounted.SequenceEqual(expected, ReferenceEqualityComparer.Instance)) return;
        }

        if (_pullRequestReadingRestored) return;
        var maximum = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var remembered = owner.PullRequestReadingOffset(scope.Value);
        if (maximum == 0 && remembered > 0) return;
        _pullRequestReadingRestored = true;
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(remembered, 0, maximum));
    }

    private void RememberPullRequestReadingOffset(object? sender, ScrollChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || !scroll.IsEffectivelyVisible || !_pullRequestReadingRestored ||
            !ReferenceEquals(_pullRequestReadingOwner, _workspace) ||
            _workspace is not { CurrentPullRequestReadingScope: { } scope } owner ||
            scope != _visiblePullRequestReadingScope ||
            scope.ActivityGroupSignature is not null &&
                (owner.PrActivityCommentGroup is not { IsExpanded: true } ||
                 !ReferenceEquals(_pullRequestReadingRow, owner.SelectedPullRequest)) ||
            scope.ActivityTimelineSignature is not null && !ReferenceEquals(_pullRequestReadingRow, owner.SelectedPullRequest) ||
            args.OffsetDelta.Y == 0) return;

        if (scope.ActivityTimelineSignature is not null && owner.IsVirtualPrActivityTimeline)
        {
            if (_virtualPrActivityUserInput) QueueVirtualPrActivityCapture(owner, scope);
            return;
        }
        if (args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0) return;
        owner.SetPullRequestReadingOffset(scope, scroll.Offset.Y);
    }
}
