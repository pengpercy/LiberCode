using System.Globalization;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Integrations;

/// <summary>Passive temporal labels from one already loaded PR observation.</summary>
public static class PullRequestReviewDisplayEvidence
{
    // A commit's committedDate is not a push receipt. This is only a
    // relationship between timestamps in the immutable Summary row, not
    // a current review/merge-policy decision or a source of authority.
    public static IReadOnlySet<string> ApprovalsBeforeObservedCommit(PullRequestDetail model)
    {
        var output = new HashSet<string>(StringComparer.Ordinal);
        if (model.State != "OPEN" || !model.IsObservedOpenForDisplay || model.Number <= 0 ||
            model.Repository is not { Length: > 0 and <= 512 } repository ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute("github.com/" + repository) is null ||
            model.IssueReferenceRepository is not { IsAbsoluteUri: true } home ||
            home.AbsoluteUri != "https://github.com/" + repository + "/" ||
            model.Url != home.AbsoluteUri + "pull/" + model.Number.ToString(CultureInfo.InvariantCulture) ||
            model.UpdatedAt is not { } updated || !KnownTime(updated) ||
            model.ActivityTimeline is not { Count: >= 3 and <= 256 } timeline ||
            model.ReviewVerdicts is not { Count: > 0 and <= 1000 } verdicts) return output;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var decisive = new Dictionary<string, (PullRequestActivityEvent Event, bool Tied)>(StringComparer.OrdinalIgnoreCase);
        DateTimeOffset? opened = null, newest = null, firstConversation = null;
        foreach (var entry in timeline)
        {
            if (entry is null || entry.Id is not { Length: > 0 and <= 128 } || !ids.Add(entry.Id) ||
                !KnownTime(entry.At) || entry.At > updated) return output;
            switch (entry.Kind)
            {
                case "opened":
                    if (opened is not null || entry.Id != "created" || entry.Comment is not null) return output;
                    opened = entry.At;
                    break;
                case "commit":
                    if (entry.Comment is not null || entry.Id.Length is < 7 or > 64 ||
                        !entry.Id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')) return output;
                    if (newest is null || entry.At > newest.Value) newest = entry.At;
                    break;
                case "review":
                    if (entry.Comment is not { } review || review.CreatedAt != entry.At ||
                        review.ActivityObservationId != entry.Id || review.ActivityReviewState is not
                            ("APPROVED" or "CHANGES_REQUESTED" or "COMMENTED") || !ValidLogin(review.Author)) return output;
                    MarkConversation(entry.At);
                    if (review.ActivityReviewState == "COMMENTED") break;
                    if (!decisive.TryGetValue(review.Author, out var previous) || entry.At > previous.Event.At)
                        decisive[review.Author] = (entry, false);
                    else if (entry.At == previous.Event.At)
                        decisive[review.Author] = (previous.Event, true);
                    break;
                case "comment":
                    if (entry.Comment is not { IsActivityReview: false } comment || comment.CreatedAt != entry.At)
                        return output;
                    MarkConversation(entry.At);
                    break;
                default: return output;
            }
        }
        if (opened is not { } created || newest is not { } latest || firstConversation < created) return output;

        // A verdict binds one exact latest decisive reviewer event. Reject
        // case-fold duplicates, missing/deleted authors, ties and inconsistent
        // receipts. A later COMMENTED event does not change that verdict.
        var seenReviewers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicateReviewers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var verdict in verdicts)
            if (ValidLogin(verdict.Reviewer) && !seenReviewers.Add(verdict.Reviewer)) duplicateReviewers.Add(verdict.Reviewer);
        foreach (var verdict in verdicts)
        {
            if (!verdict.Approved || !ValidLogin(verdict.Reviewer) ||
                string.Equals(verdict.Reviewer, "GitHub", StringComparison.OrdinalIgnoreCase) ||
                duplicateReviewers.Contains(verdict.Reviewer) || verdict.SubmittedAt < created || verdict.SubmittedAt >= latest ||
                !decisive.TryGetValue(verdict.Reviewer, out var receipt) || receipt.Tied ||
                receipt.Event.At != verdict.SubmittedAt || receipt.Event.Comment is not { } review ||
                review.Author != verdict.Reviewer || review.ActivityReviewState != "APPROVED") continue;
            output.Add(verdict.Reviewer);
        }
        return output;

        void MarkConversation(DateTimeOffset at)
        {
            if (firstConversation is null || at < firstConversation.Value) firstConversation = at;
        }
    }

    private static bool KnownTime(DateTimeOffset time) => time > DateTimeOffset.UnixEpoch && time < DateTimeOffset.MaxValue;
    private static bool ValidLogin(string? login) => login is { Length: > 0 and <= 80 } &&
        login.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '[' or ']');
}
