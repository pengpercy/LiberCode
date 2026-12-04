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

    public static int AdjacentInGroup<T>(IReadOnlyList<T> ordered, int index, int direction, Func<T, bool> favorite)
    {
        if (direction is not (-1 or 1) || index < 0 || index >= ordered.Count) return -1;
        var other = index + direction;
        return other >= 0 && other < ordered.Count && favorite(ordered[index]) == favorite(ordered[other]) ? other : -1;
    }
}
