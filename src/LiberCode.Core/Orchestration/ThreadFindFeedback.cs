namespace LiberCode.Core.Orchestration;

public enum ThreadFindFeedbackKind { Empty, Searching, Failed, NoResults, Matches }

public readonly record struct ThreadFindAnnouncement(long Navigation, string Text, bool Provisional)
{
    public static ThreadFindAnnouncement? Next(ThreadFindAnnouncement? previous, long navigation,
        string text, bool settled, bool provisional = false)
    {
        if (!settled) return previous;
        if (previous is { } current && current.Navigation == navigation &&
            (!current.Provisional || current.Text == text))
            return previous;
        return new(navigation, text, provisional);
    }
}

public static class ThreadFindFeedback
{
    public static ThreadFindFeedbackKind Describe(bool open, string? query, bool pending, bool failed, int total) =>
        !open || string.IsNullOrWhiteSpace(query) ? ThreadFindFeedbackKind.Empty
        : pending ? ThreadFindFeedbackKind.Searching
        : failed ? ThreadFindFeedbackKind.Failed
        : total <= 0 ? ThreadFindFeedbackKind.NoResults
        : ThreadFindFeedbackKind.Matches;

    public static string HighlightQuery(bool open, string? query, bool hasCurrentMatch) =>
        open && hasCurrentMatch ? query?.Trim() ?? "" : "";

    public static int Step(int index, int total, int delta)
    {
        if (total <= 0) return 0;
        var clamped = Math.Clamp(index, 0, total - 1);
        return (int)((((long)clamped + delta) % total + total) % total);
    }
}
