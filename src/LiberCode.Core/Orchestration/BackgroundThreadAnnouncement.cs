namespace LiberCode.Core.Orchestration;

/// <summary>Deltas for the native window's polite background-conversation live region.</summary>
public static class BackgroundThreadAnnouncement
{
    public const int MaximumThreads = 4096;
    private const int MaximumAttentionKeys = 128;
    private const int MaximumAttentionIdLength = 256;
    internal readonly record struct AttentionKey(Request Kind, string Id);
    public enum Request { Approval, Input }
    public enum Outcome { Done, Failed, Stopped, RolledBack }
    public enum Kind { NeedsApproval, NeedsInput, Done, Failed, Stopped }
    public sealed record Snapshot(string Id, string Title, Request? Pending, string? RequestId, string? RunId,
        Outcome? Terminal, string? ActiveRunId, bool Snoozed)
    {
        public DateTimeOffset? CompletedAt { get; init; }
    }
    public sealed record MemoryEntry(Request? Pending, string? RequestId, string? SettledRunId,
        DateTimeOffset? LatestCompletion = null)
    {
        internal IReadOnlyList<AttentionKey> Attended { get; init; } = [];
        internal bool AttentionOverflow { get; init; }
    }
    public sealed record Notice(Kind Kind, string ThreadId, string Title);
    public sealed record Frame(IReadOnlyDictionary<string, MemoryEntry> Memory, IReadOnlyList<Notice> Notices);

    public static Frame Next(IReadOnlyDictionary<string, MemoryEntry> previous, IReadOnlyList<Snapshot> live, string? openId)
    {
        var memory = new Dictionary<string, MemoryEntry>(StringComparer.Ordinal);
        var notices = new List<Notice>();
        if (live.Count > MaximumThreads) return new(memory, notices);
        foreach (var thread in live)
        {
            if (string.IsNullOrEmpty(thread.Id) || memory.ContainsKey(thread.Id))
                return new(new Dictionary<string, MemoryEntry>(StringComparer.Ordinal), []);
            previous.TryGetValue(thread.Id, out var before);
            var knownRun = string.IsNullOrEmpty(thread.RunId) ? null : thread.RunId;
            var outcome = thread.Terminal switch
            {
                Outcome.Done => Kind.Done,
                Outcome.Failed => Kind.Failed,
                Outcome.Stopped => Kind.Stopped,
                _ => (Kind?)null
            };
            var latestCompletion = before?.LatestCompletion;
            var completedAt = outcome == Kind.Done && knownRun is not null ? thread.CompletedAt : null;
            var staleCompletion = completedAt is { } at && latestCompletion is { } newest && at <= newest;
            if (completedAt is { } next && !staleCompletion)
                latestCompletion = next;
            // A delayed Done must not roll back either successful-completion history or
            // the settled run identity used to deduplicate failed/stopped outcomes.
            var settled = !staleCompletion && knownRun is not null && thread.Terminal is not null
                ? knownRun : before?.SettledRunId;
            // Keep the current request identity separate from the identities already
            // seen across one uninterrupted attention stretch. In particular, a
            // foreground/cold observation consumes its key without announcing.
            IReadOnlyList<AttentionKey> attended = thread.Pending is null ? [] : before?.Attended ?? [];
            var overflow = thread.Pending is not null && before?.AttentionOverflow == true;
            var freshAttention = false;
            if (thread.Pending is { } pending)
            {
                if (thread.RequestId is null)
                    freshAttention = pending != before?.Pending || before?.RequestId is not null;
                else if (!overflow)
                {
                    var key = new AttentionKey(pending, thread.RequestId);
                    if (!attended.Contains(key))
                    {
                        if (attended.Count >= MaximumAttentionKeys || key.Id.Length > MaximumAttentionIdLength)
                            overflow = true; // Keyed requests remain quiet until a real non-attention frame.
                        else
                        {
                            attended = [.. attended, key];
                            freshAttention = true;
                        }
                    }
                }
            }
            memory.Add(thread.Id, new(thread.Pending, thread.RequestId, settled, latestCompletion)
            {
                Attended = attended,
                AttentionOverflow = overflow,
            });
            // Keep muted states current; remounting, switching or waking never plays old activity.
            if (before is null || thread.Id == openId) continue;
            if (thread.Pending is { } request && freshAttention)
                notices.Add(new(request == Request.Approval ? Kind.NeedsApproval : Kind.NeedsInput, thread.Id, thread.Title));
            // Snooze mutes background terminal outcomes, not fresh requests for input.
            if (!thread.Snoozed && !staleCompletion && outcome is { } end && knownRun is not null && knownRun != before.SettledRunId &&
                (thread.ActiveRunId is null || thread.ActiveRunId == knownRun))
                notices.Add(new(end, thread.Id, thread.Title));
        }
        return new(memory, notices);
    }
}
