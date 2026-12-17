using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _pullRequestReadingOwner;
    private MainWindowViewModel.PullRequestReadingScope? _visiblePullRequestReadingScope;
    private bool _pullRequestReadingRestored;

    internal bool TryRevealLoadedIssueComment(MarkdownBody origin, Uri uri)
    {
        var scroll = InspectorPullRequestScroll;
        if (!scroll.IsEffectivelyVisible || !scroll.IsVisualAncestorOf(origin) ||
            _workspace?.LoadedIssueComment(uri) is not { } comment) return false;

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
