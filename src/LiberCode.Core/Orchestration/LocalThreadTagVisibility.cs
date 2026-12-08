namespace LiberCode.Core.Orchestration;

/// <summary>Local catalog presentation only; not an authorization boundary.</summary>
public static class LocalThreadTagVisibility
{
    public static IReadOnlySet<string> Hidden(IReadOnlySet<string> loaded,
        IReadOnlyDictionary<string, string> delegationParents, IReadOnlySet<string> exactTagMatches)
    {
        var visibility = new Dictionary<string, bool>(StringComparer.Ordinal);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in loaded)
        {
            var path = new List<string>();
            var current = id;
            bool isHidden;
            while (!visibility.TryGetValue(current, out isHidden))
            {
                if (!loaded.Contains(current)) { isHidden = true; break; }
                // Seed visible before following parents so malformed cycles resolve without recursion.
                visibility[current] = false;
                path.Add(current);
                if (delegationParents.TryGetValue(current, out var parent)) current = parent;
                else { isHidden = exactTagMatches.Contains(current); break; }
            }

            foreach (var visited in path) visibility[visited] = isHidden;
            if (isHidden) hidden.Add(id);
        }
        return hidden;
    }
}
