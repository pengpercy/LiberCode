namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal readonly record struct PullRequestReadingScope(string Repository, string Url, int Number, string SubTab,
        string? ActivityGroupSignature = null, bool ActivityNewestFirst = false, string? ActivityTimelineSignature = null);

    // Session-only state. A fresh inspector view can restore its position from
    // the retained workspace, without sharing it across PRs or subtabs.
    private readonly Dictionary<PullRequestReadingScope, double> _pullRequestReadingPositions = [];

    internal PullRequestReadingScope? CurrentPullRequestReadingScope =>
        IsRightPanelOpen && IsPullRequestTab && SelectedPullRequest is { Number: > 0, Url.Length: > 0 } pr
            ? IsPrActivitySubTab && CurrentPrActivityTimeline(pr).Count > 0 && pr.ActivityTimelineSignature is { } signature
                ? new(pr.Repository, pr.Url, pr.Number, ActivePullRequestSubTab,
                    ActivityNewestFirst: IsPrActivityNewestFirst, ActivityTimelineSignature: signature)
                : IsPrActivitySubTab && PrActivityCommentGroup is { } group && ReferenceEquals(group.Row, pr)
                    ? new(pr.Repository, pr.Url, pr.Number, ActivePullRequestSubTab, group.Signature, IsPrActivityNewestFirst)
                    : new(pr.Repository, pr.Url, pr.Number, ActivePullRequestSubTab)
            : null;

    internal readonly record struct PullRequestActivityAnchor(string EventId, double Y);
    private readonly record struct VirtualActivityKey(PullRequestReadingScope Scope, string Project, string? Thread, string Checkout);
    private readonly Dictionary<VirtualActivityKey, PullRequestActivityAnchor> _virtualPrActivityPositions = [];

    private VirtualActivityKey? VirtualActivityScope(PullRequestReadingScope scope) =>
        CurrentPullRequestReadingScope == scope && IsVirtualPrActivityTimeline &&
        SelectedPullRequest?.ActivityReviewScope is { } receipt
            ? new(scope, receipt.Project, receipt.Thread, receipt.Directory) : null;

    internal PullRequestActivityAnchor? VirtualPrActivityAnchor(PullRequestReadingScope scope) =>
        VirtualActivityScope(scope) is { } key && _virtualPrActivityPositions.TryGetValue(key, out var anchor) ? anchor : null;

    internal void RememberVirtualPrActivityAnchor(PullRequestReadingScope scope, PullRequestActivityAnchor? anchor)
    {
        if (VirtualActivityScope(scope) is not { } key) return;
        if (anchor is null) { _virtualPrActivityPositions.Remove(key); return; }
        if (!double.IsFinite(anchor.Value.Y) || anchor.Value.EventId.Length is 0 or > 64) return;
        const int capacity = 64;
        if (_virtualPrActivityPositions.Count == capacity && !_virtualPrActivityPositions.ContainsKey(key))
            _virtualPrActivityPositions.Remove(_virtualPrActivityPositions.Keys.First());
        _virtualPrActivityPositions[key] = anchor.Value;
    }

    internal double PullRequestReadingOffset(PullRequestReadingScope scope) =>
        _pullRequestReadingPositions.GetValueOrDefault(scope);

    internal void SetPullRequestReadingOffset(PullRequestReadingScope scope, double offset)
    {
        if (!double.IsFinite(offset) || offset < 0) return;
        if (offset == 0)
        {
            _pullRequestReadingPositions.Remove(scope);
            return;
        }

        const int capacity = 64;
        if (_pullRequestReadingPositions.Count == capacity && !_pullRequestReadingPositions.ContainsKey(scope))
            _pullRequestReadingPositions.Remove(_pullRequestReadingPositions.Keys.First());
        _pullRequestReadingPositions[scope] = offset;
    }
}
