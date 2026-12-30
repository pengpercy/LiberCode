using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

// A passive disclosure of the exact loaded comment snapshot. It is not a provider
// observation, lease or authority to fetch or activate anything.
public sealed class PullRequestActivityCommentGroup : ObservableObject
{
    internal PullRequestActivityCommentGroup(PullRequestItemViewModel row, string signature, bool expanded)
    {
        Row = row;
        Signature = signature;
        _isExpanded = expanded;
    }

    internal PullRequestItemViewModel Row { get; }
    internal string Signature { get; }
    public string Label => Row.CommentsHeaderLabel;
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; internal set => SetProperty(ref _isExpanded, value); }
}

public sealed partial class MainWindowViewModel
{
    private readonly record struct ActivityCommentGroupKey(string Repository, string Url, int Number, string Signature);
    private readonly HashSet<ActivityCommentGroupKey> _expandedActivityCommentGroups = [];
    private PullRequestActivityCommentGroup? _prActivityCommentGroup;

    public PullRequestActivityCommentGroup? PrActivityCommentGroup
    {
        get => _prActivityCommentGroup;
        private set => SetProperty(ref _prActivityCommentGroup, value);
    }

    private ActivityCommentGroupKey? ActivityCommentKey(PullRequestItemViewModel row)
    {
        // Unknown, mixed, ambiguous, exceptionally large or additionally revealed
        // comments keep the existing flat Activity. This does not infer a richer
        // timeline from a partial provider model.
        if (row.Number <= 0 || row.Repository.Length is 0 or > 256 ||
            row.HasAdditionalRevealedIssueComments || row.Comments.Count is < 2 or > 256 ||
            row.Model.ReviewVerdicts is { Count: > 0 } || row.Model.BodyReviewFindings is { Count: > 0 } ||
            CurrentPrActivityReviews(row).Count > 0 || CurrentPrActivityTimeline(row).Count > 0)
            return null;
        var parts = row.Repository.Split('/');
        if (parts.Length != 2 || parts.Any(part => part.Length == 0 || part is "." or ".." ||
            part.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))))
            return null;
        if (row.Url != $"https://github.com/{row.Repository}/pull/{row.Number.ToString(CultureInfo.InvariantCulture)}")
            return null;

        var prefix = row.Url + "#issuecomment-";
        var ids = new HashSet<ulong>();
        var entries = new List<(ulong Id, long Ticks)>(row.Comments.Count);
        foreach (var comment in row.Comments)
        {
            if (comment.CreatedAt is not { } time || comment.IssueCommentUrl is not { } anchor ||
                !anchor.StartsWith(prefix, StringComparison.Ordinal))
                return null;
            var digits = anchor.AsSpan(prefix.Length);
            if (digits.Length is 0 or > 20 || digits[0] == '0' || digits.IndexOfAnyExceptInRange('0', '9') >= 0 ||
                !ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !ids.Add(id))
                return null;
            entries.Add((id, time.UtcTicks));
        }
        // Include exact membership and timestamps, independent of display order.
        // No comment bodies, author names or provider data are retained in keys.
        var signature = string.Join(";", entries.OrderBy(entry => entry.Ticks).ThenBy(entry => entry.Id)
            .Select(entry => string.Create(CultureInfo.InvariantCulture, $"{entry.Id}:{entry.Ticks}")));
        return new(row.Repository, row.Url, row.Number, signature);
    }

    private void RefreshPrActivityCommentGroup()
    {
        if (!IsRightPanelOpen || !IsPullRequestTab || !IsPrActivitySubTab || SelectedPullRequest is not { } row ||
            ActivityCommentKey(row) is not { } key)
            PrActivityCommentGroup = null;
        else if (PrActivityCommentGroup is not { } current ||
            !ReferenceEquals(current.Row, row) || current.Signature != key.Signature)
            PrActivityCommentGroup = new(row, key.Signature, _expandedActivityCommentGroups.Contains(key));

        OnPropertyChanged(nameof(VisiblePrActivityComments));
        OnPropertyChanged(nameof(HasPrActivityEntries));
        OnPropertyChanged(nameof(HasPrActivityTimeline));
        OnPropertyChanged(nameof(IsVirtualPrActivityTimeline));
        OnPropertyChanged(nameof(VisiblePrActivityTimeline));
    }

    internal bool OwnsPrActivityCommentGroup(PullRequestActivityCommentGroup group) =>
        IsRightPanelOpen && IsPullRequestTab && IsPrActivitySubTab &&
        ReferenceEquals(PrActivityCommentGroup, group) && ReferenceEquals(SelectedPullRequest, group.Row) &&
        ActivityCommentKey(group.Row) is { } key && key.Signature == group.Signature;

    internal bool TogglePrActivityCommentGroup(PullRequestActivityCommentGroup group)
    {
        if (!OwnsPrActivityCommentGroup(group)) return false;
        var key = new ActivityCommentGroupKey(group.Row.Repository, group.Row.Url, group.Row.Number, group.Signature);
        if (group.IsExpanded)
            _expandedActivityCommentGroups.Remove(key);
        else
        {
            const int capacity = 64;
            if (_expandedActivityCommentGroups.Count == capacity && !_expandedActivityCommentGroups.Contains(key))
                _expandedActivityCommentGroups.Remove(_expandedActivityCommentGroups.First());
            _expandedActivityCommentGroups.Add(key);
        }
        group.IsExpanded = !group.IsExpanded;
        OnPropertyChanged(nameof(VisiblePrActivityComments));
        return true;
    }
}
