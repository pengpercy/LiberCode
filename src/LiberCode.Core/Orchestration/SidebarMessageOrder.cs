namespace LiberCode.Core.Orchestration;

/// <summary>Stable visible message keys for one search. Never retains snippets or conversations.</summary>
public sealed class SidebarMessageOrder
{
    public const int LateRoom = 3;

    private SidebarMessageOrder(string query, string[] keys, int shown) =>
        (Query, Keys, Shown) = (query, Array.AsReadOnly(keys), shown);

    public string Query { get; }
    public IReadOnlyList<string> Keys { get; }
    public int Shown { get; }

    // The caller ranks live results first. Before settlement even a later
    // batch can take the first slot. Afterwards protect only shown survivors,
    // never a recycled key whose original transcript has been revoked.
    public static SidebarMessageOrder Next(SidebarMessageOrder? previous, string query,
        IReadOnlyList<string> ranked, int limit, bool locked, IReadOnlySet<string>? stillVisible = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var same = previous?.Query == query;
        var shown = Math.Min(limit, ranked.Count);
        if (same && locked && previous is not null)
        {
            var listed = ranked.ToHashSet(StringComparer.Ordinal);
            var kept = previous.Keys.Take(previous.Shown)
                .Where(id => listed.Contains(id) && stillVisible?.Contains(id) != false).ToArray();
            var held = kept.ToHashSet(StringComparer.Ordinal);
            var seen = previous.Keys.ToHashSet(StringComparer.Ordinal);
            var rest = ranked.Where(id => !held.Contains(id)).ToArray();
            var arrived = Math.Min(LateRoom, rest.Count(id => !seen.Contains(id)));
            ranked = [.. kept, .. rest];
            shown = (int)Math.Min(ranked.Count, Math.Min((long)limit + LateRoom,
                Math.Max(limit, (long)kept.Length + arrived)));
        }
        if (same && previous is not null && previous.Shown == shown && previous.Keys.SequenceEqual(ranked))
            return previous;
        return new(query, ranked.ToArray(), shown);
    }
}
