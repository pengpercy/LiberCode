using Avalonia;
using Avalonia.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _pullRequestReadingOwner;
    private MainWindowViewModel.PullRequestReadingScope? _visiblePullRequestReadingScope;
    private bool _pullRequestReadingRestored;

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
