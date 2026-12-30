using System.Globalization;
using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

// All entries in one section are contiguous in the chosen display order.
// Individual comments preserve their exact existing loaded row identity.
public sealed record PullRequestActivityTimelineSection(IReadOnlyList<PullRequestActivityEvent> Events)
{
    public bool IsCommentGroup => Events[0].IsConversation;
    public string Heading => IsCommentGroup ? string.Format(CultureInfo.CurrentCulture,
        UiText.T("{0} 条动态评论"), Events.Count) : "";
}

public sealed partial class MainWindowViewModel
{
    private IReadOnlyList<PullRequestActivityEvent> CurrentPrActivityTimeline(PullRequestItemViewModel row) =>
        OwnsPrActivityObservation(row) && !row.HasAdditionalRevealedIssueComments
            ? row.Model.ActivityTimeline ?? [] : [];

    public bool HasPrActivityTimeline => SelectedPullRequest is { } row && CurrentPrActivityTimeline(row).Count > 0;

    // Only long, already-admitted commit observations use the virtual panel.
    // Comments/reviews keep their existing fully mounted groups and link reveal.
    public bool IsVirtualPrActivityTimeline => SelectedPullRequest is { } row &&
        CurrentPrActivityTimeline(row) is { Count: >= 65 and <= 258 } events &&
        events.Count(item => item.IsCommit) >= 64 &&
        events.All(item => item.Comment is null && (item.IsCommit || item.IsOpened || item.IsMerged || item.IsClosed));

    public IReadOnlyList<PullRequestActivityTimelineSection> VisiblePrActivityTimeline
    {
        get
        {
            if (SelectedPullRequest is not { } row || CurrentPrActivityTimeline(row) is not { Count: > 0 } events)
                return [];
            IEnumerable<PullRequestActivityEvent> ordered = IsPrActivityNewestFirst ? events : events.OrderBy(item => item.At);
            var groups = new List<PullRequestActivityTimelineSection>();
            var pending = new List<PullRequestActivityEvent>();
            foreach (var item in ordered)
            {
                if (item.IsConversation) { pending.Add(item); continue; }
                Flush();
                groups.Add(new(Array.AsReadOnly(new[] { item })));
            }
            Flush();
            return groups.AsReadOnly();

            void Flush()
            {
                if (pending.Count == 0) return;
                groups.Add(new(Array.AsReadOnly(pending.ToArray())));
                pending.Clear();
            }
        }
    }
}
