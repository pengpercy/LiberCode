namespace LiberCode.Core.Orchestration;

public static class PaletteOpeningOrder
{
    private const int MaximumItems = 4096;

    /// <summary>
    /// Retains the opening sequence for surviving IDs within one rank and section,
    /// then appends new IDs in their current sequence. Only current items are returned.
    /// The caller owns the visit and ranking boundaries.
    /// </summary>
    public static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> ranked, IReadOnlyList<string>? openingIds,
        Func<T, string> key)
    {
        if (openingIds is null || ranked.Count == 0 ||
            ranked.Count > MaximumItems || openingIds.Count > MaximumItems)
            return ranked;

        var live = new Dictionary<string, T>(ranked.Count, StringComparer.Ordinal);
        var currentOrder = new List<string>(ranked.Count);
        foreach (var item in ranked)
        {
            var id = key(item);
            if (live.TryAdd(id, item)) currentOrder.Add(id);
        }

        var result = new List<T>(live.Count);
        Append(openingIds);
        Append(currentOrder);
        return result;

        void Append(IReadOnlyList<string> ids)
        {
            foreach (var id in ids)
                if (live.Remove(id, out var item))
                    result.Add(item);
        }
    }
}
