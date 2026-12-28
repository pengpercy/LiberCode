using System.Text.Json;

namespace LiberCode.Core.Integrations;

// Transient presentation only. A commit ID here is a literal label, not a
// navigation target or evidence that this working copy has that object.
public sealed record PullRequestActivityEvent(string Id, string Kind, DateTimeOffset At,
    string Detail, PullRequestCommentItem? Comment = null)
{
    public string AtLabel => At.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture);
    public bool IsOpened => Kind == "opened";
    public bool IsCommit => Kind == "commit";
    public bool IsMerged => Kind == "merged";
    public bool IsClosed => Kind == "closed";
    public bool IsConversation => Kind == "comment" || Kind == "review" &&
        Comment?.ActivityReviewState == "COMMENTED";
}

public sealed partial class GitHubSourceControlService
{
    private static IReadOnlyList<PullRequestActivityEvent>? ReadActivityTimeline(JsonElement pr,
        IReadOnlyList<PullRequestCommentItem> comments)
    {
        try { return ReadActivityTimelineCore(pr, comments); }
        catch (InvalidOperationException) { return null; }
    }

    private static IReadOnlyList<PullRequestActivityEvent>? ReadActivityTimelineCore(JsonElement pr,
        IReadOnlyList<PullRequestCommentItem> comments)
    {
        const int maxRows = 256, maxText = 128 * 1024;
        if (!UniqueActivityProperties(pr) ||
            !TryActivityTime(Value(pr, "createdAt"), out var created) ||
            !TryOptionalTime("mergedAt", out var merged) || !TryOptionalTime("closedAt", out var closed) ||
            Property(pr, "state").ValueKind != JsonValueKind.String ||
            Value(pr, "state") is not ("OPEN" or "CLOSED" or "MERGED") ||
            (Value(pr, "state") == "OPEN" && (merged is not null || closed is not null)) ||
            (Value(pr, "state") == "CLOSED" && (closed is null || merged is not null)) ||
            (Value(pr, "state") == "MERGED" && merged is null) ||
            merged < created || closed < created || merged is { } m && closed is { } c && c < m ||
            Property(pr, "commits") is not { ValueKind: JsonValueKind.Array } commits ||
            commits.GetArrayLength() > maxRows ||
            Property(pr, "comments") is not { ValueKind: JsonValueKind.Array } rawComments ||
            rawComments.GetArrayLength() != comments.Count ||
            ReadActivityReviewsCore(pr, allowEmpty: true) is not { } reviews ||
            rawComments.GetArrayLength() + commits.GetArrayLength() + reviews.Count > maxRows)
            return null;

        var ids = new HashSet<string>(StringComparer.Ordinal) { "created", "merged", "closed" };
        var entries = new List<PullRequestActivityEvent> { new("created", "opened", created, "") };
        var text = 0;
        foreach (var commit in commits.EnumerateArray())
        {
            if (!UniqueActivityProperties(commit) ||
                Value(commit, "oid") is not { Length: >= 7 and <= 64 } oid ||
                !oid.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f') || !ids.Add(oid) ||
                !TryActivityTime(Value(commit, "committedDate"), out var time) ||
                Value(commit, "messageHeadline") is not { Length: <= 1024 } headline ||
                !IsLiteralActivityText(headline, multiline: false) ||
                headline.Contains('\u2028') || headline.Contains('\u2029') ||
                (text += headline.Length) > maxText) return null;
            entries.Add(new(oid, "commit", time, headline));
        }
        var ordinal = 0;
        foreach (var comment in rawComments.EnumerateArray())
        {
            var item = comments[ordinal++];
            if (!UniqueActivityProperties(comment) || !TryActivityId(comment, ids) ||
                !TryActivityTime(Value(comment, "createdAt"), out var time) ||
                time != item.CreatedAt || time < created ||
                Property(comment, "body").ValueKind != JsonValueKind.String ||
                item.Body.Length > 4096 || !IsLiteralActivityText(item.Body, multiline: true) ||
                !UniqueActivityProperties(Property(comment, "author")) ||
                Value(Property(comment, "author"), "login") is not { Length: > 0 and <= 80 } author ||
                author != item.Author || !author.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '[' or ']') ||
                (text += item.Body.Length + author.Length) > maxText) return null;
            entries.Add(new(Value(comment, "id")!, "comment", time, "", item));
        }
        // Even omitted/dismissed reviews reserve their identities. An exact
        // valid review receipt is reused as inert text, never a comment route.
        foreach (var review in Property(pr, "reviews").EnumerateArray())
            if (!TryActivityId(review, ids)) return null;
        foreach (var review in reviews)
        {
            if (review.CreatedAt is not { } time || time < created ||
                review.ActivityObservationId is not { } id ||
                (text += review.Body.Length + review.Author.Length) > maxText) return null;
            entries.Add(new(id, "review", time, "", review));
        }
        if (merged is { } mergedTime) entries.Add(new("merged", "merged", mergedTime, ""));
        else if (closed is { } closedTime) entries.Add(new("closed", "closed", closedTime, ""));
        return Array.AsReadOnly(entries.OrderByDescending(item => item.At).ToArray());

        bool TryOptionalTime(string name, out DateTimeOffset? result)
        {
            result = null;
            var raw = Property(pr, name);
            if (raw.ValueKind == JsonValueKind.Null) return true;
            if (raw.ValueKind != JsonValueKind.String || !TryActivityTime(raw.GetString(), out var time))
                return false;
            result = time;
            return true;
        }
    }
}
