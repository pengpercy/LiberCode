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
            return scroll.GetVisualDescendants().OfType<PullRequestSummaryCommentView>()
                .Any(row => row.TryFocusCollapsedComment(comment));
        if (!target.Focus(NavigationMethod.Tab)) return false;
        target.BringIntoView(new Rect(0, 0, target.Bounds.Width, Math.Min(target.Bounds.Height, scroll.Viewport.Height)));
        return true;
    }

    private void RestorePullRequestReadingOffset(object? sender, EventArgs args)
    {
        PostIssueCommentWake();
        var scroll = InspectorPullRequestScroll;
        var scope = _workspace?.CurrentPullRequestReadingScope;
        if (!ReferenceEquals(_pullRequestReadingOwner, _workspace) || _visiblePullRequestReadingScope != scope)
        {
            _pullRequestReadingOwner = _workspace;
            _visiblePullRequestReadingScope = scope;
            _pullRequestReadingRestored = false;
        }

        if (scope is null || _pullRequestReadingRestored || !scroll.IsEffectivelyVisible ||
            _workspace is not { } owner || scroll.Viewport.Height <= 0) return;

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
            args.OffsetDelta.Y == 0 || args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0) return;

        owner.SetPullRequestReadingOffset(scope, scroll.Offset.Y);
    }
}
