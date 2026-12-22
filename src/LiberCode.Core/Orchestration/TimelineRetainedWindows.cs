using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>In-memory ordinal plan for one caller-owned timeline snapshot. No rows are materialized.</summary>
public static class TimelineRetainedWindows
{
    public readonly record struct Span(int Start, int End)
    {
        public int Length => End - Start;
        public bool Contains(int ordinal) => Start <= ordinal && ordinal < End;
    }

    public readonly record struct Anchor(int Ordinal, string TurnId);
    public readonly record struct Request(Span Window, Anchor Anchor);
    public readonly record struct Budget(int Turns, int PresentationItems);
    public enum GapEdge { Earlier, Later }

    public sealed class Plan
    {
        private readonly IReadOnlyList<ChatTurnRecord> _snapshot;
        private readonly int _count;
        private readonly Span[] _windows;
        private readonly Budget _remaining;

        public IReadOnlyList<Span> Windows { get; }
        public IReadOnlyList<Span> Gaps { get; }

        internal Plan(IReadOnlyList<ChatTurnRecord> snapshot, Span[] windows, Budget remaining)
        {
            _snapshot = snapshot;
            _count = snapshot.Count;
            _windows = windows;
            _remaining = remaining;
            Windows = Array.AsReadOnly(windows);
            Gaps = Array.AsReadOnly(Enumerable.Range(0, windows.Length - 1)
                .Select(i => new Span(windows[i].End, windows[i + 1].Start)).ToArray());
        }

        // The UI must also reject callbacks from any prior visit/revision. Reference and count
        // protect against consuming a plan on a different immutable snapshot, not in-place edits.
        public bool IsFor(IReadOnlyList<ChatTurnRecord> turns) => ReferenceEquals(_snapshot, turns) && _count == turns.Count;

        /// <summary>Fill from just one edge of an exact current internal gap; preserves all existing windows.</summary>
        public bool TryFill(IReadOnlyList<ChatTurnRecord> turns, Span gap, GapEdge edge, out Plan? plan)
        {
            plan = null;
            if (!IsFor(turns) || !Gaps.Contains(gap) || edge is not (GapEdge.Earlier or GapEdge.Later))
                return false;

            var lowerEdge = edge == GapEdge.Earlier;
            var limit = lowerEdge
                ? Math.Min(gap.End, TimelineHistoryPaging.PageEnd(turns, gap.Start, TimelineHistoryPaging.EarlierUserTurns))
                : Math.Max(gap.Start, TimelineHistoryPaging.PageStart(turns, gap.End, TimelineHistoryPaging.EarlierUserTurns));
            var ordinal = lowerEdge ? gap.Start : gap.End;
            var remaining = _remaining;
            while (ordinal != limit)
            {
                var next = lowerEdge ? ordinal : ordinal - 1;
                if (!TrySpend(turns[next], ref remaining)) break;
                ordinal += lowerEdge ? 1 : -1;
            }
            if (ordinal == (lowerEdge ? gap.Start : gap.End)) return false;

            var added = lowerEdge ? new Span(gap.Start, ordinal) : new Span(ordinal, gap.End);
            plan = new(turns, Merge([.. _windows, added]), remaining);
            return true;
        }
    }

    /// <summary>
    /// The caller supplies windows from the same authoritative ordinal sequence, genuine durable IDs
    /// (not lease aliases), and its presentation budget. The planner does not select or evict anchors.
    /// </summary>
    public static bool TryCreate(IReadOnlyList<ChatTurnRecord> turns, IReadOnlyList<Request> requests,
        Budget budget, out Plan? plan)
    {
        plan = null;
        if (requests.Count is < 1 or > 3 || budget.Turns is < 1 or > TimelineHistoryPaging.MaximumDetachedTurns
            || budget.PresentationItems is < 1 or > TimelineHistoryPaging.MaximumPageItems)
            return false;

        var ranges = new Span[requests.Count];
        for (var i = 0; i < requests.Count; i++)
        {
            var (window, anchor) = requests[i];
            if (window.Start < 0 || window.End > turns.Count || window.End <= window.Start
                || window.Length > budget.Turns || !window.Contains(anchor.Ordinal)
                || string.IsNullOrEmpty(anchor.TurnId)
                || !string.Equals(turns[anchor.Ordinal].TurnId, anchor.TurnId, StringComparison.Ordinal))
                return false;
            ranges[i] = window;
        }

        var windows = Merge(ranges);
        var remaining = budget;
        for (var i = 0; i < windows.Length; i++)
            for (var ordinal = windows[i].Start; ordinal < windows[i].End; ordinal++)
                if (!TrySpend(turns[ordinal], ref remaining)) return false;
        plan = new(turns, windows, remaining);
        return true;
    }

    private static bool TrySpend(ChatTurnRecord turn, ref Budget budget)
    {
        // The same cost estimate as TimelineHistoryPaging; caller keeps control of pixel/realized limits.
        var items = 1 + Math.Min(turn.Activities.Count, TimelineHistoryPaging.InlineActivityLimit);
        if (budget.Turns == 0 || budget.PresentationItems < items) return false;
        budget = new(budget.Turns - 1, budget.PresentationItems - items);
        return true;
    }

    private static Span[] Merge(Span[] ranges)
    {
        Array.Sort(ranges, static (left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<Span>(ranges.Length);
        foreach (var next in ranges)
        {
            if (merged.Count > 0 && next.Start <= merged[^1].End)
                merged[^1] = merged[^1] with { End = Math.Max(merged[^1].End, next.End) };
            else
                merged.Add(next);
        }
        return merged.ToArray();
    }
}
