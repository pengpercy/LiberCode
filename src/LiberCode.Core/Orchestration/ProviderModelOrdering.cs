namespace LiberCode.Core.Orchestration;

/// <summary>Sorts one instance's inventory before applying picker search or favorites grouping.</summary>
public static class ProviderModelOrdering
{
    public static T[] Sort<T>(IEnumerable<T> models, Func<T, string> modelId, IReadOnlyList<string>? preferred,
        Func<T, bool>? favorite = null)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (preferred is not null)
            for (var i = 0; i < preferred.Count; i++)
                ranks[preferred[i]] = i;
        // OrderBy/ThenBy are stable, leaving unranked inventory in discovery order.
        return models.OrderByDescending(model => favorite?.Invoke(model) == true)
            .ThenBy(model => ranks.GetValueOrDefault(modelId(model), int.MaxValue)).ToArray();
    }

    /// <summary>Reorders the displayed models without deleting the saved slots of temporarily hidden models.</summary>
    public static string[] PreserveHiddenSlots(IReadOnlyList<string> saved, IReadOnlyList<string> reorderedVisible)
    {
        var visibleIds = reorderedVisible.ToHashSet(StringComparer.Ordinal);
        var merged = new List<string>();
        var index = 0;
        foreach (var id in saved.Distinct(StringComparer.Ordinal))
        {
            if (!visibleIds.Contains(id)) merged.Add(id);
            else merged.Add(reorderedVisible[index++]);
        }
        for (; index < reorderedVisible.Count; index++) merged.Add(reorderedVisible[index]);
        return merged.ToArray();
    }

    /// <summary>Groups picker rows by the visible provider order without changing their per-provider order.</summary>
    public static T[] SortByProviderOrder<T>(IEnumerable<T> models, Func<T, string> instanceId,
        IEnumerable<string> orderedProviderIds)
    {
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in orderedProviderIds) ranks.TryAdd(id, ranks.Count);
        return models.OrderBy(model => ranks.GetValueOrDefault(instanceId(model), int.MaxValue)).ToArray();
    }

    public static int AdjacentInGroup<T>(IReadOnlyList<T> ordered, int index, int direction, Func<T, bool> favorite)
    {
        if (direction is not (-1 or 1) || index < 0 || index >= ordered.Count) return -1;
        var other = index + direction;
        return other >= 0 && other < ordered.Count && favorite(ordered[index]) == favorite(ordered[other]) ? other : -1;
    }
}
