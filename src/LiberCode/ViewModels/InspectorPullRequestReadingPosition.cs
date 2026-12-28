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
