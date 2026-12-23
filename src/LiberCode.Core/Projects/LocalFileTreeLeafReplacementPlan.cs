namespace LiberCode.Core.Projects;

public sealed record LocalFileTreeLeafReplacement(string ParentRelativePath, int ChildIndex,
    LocalFileTreeEntry Previous, LocalFileTreeEntry Current);

/// <summary>
/// Projects one changed leaf at the same sorted slot of complete, already-owned local listing snapshots.
/// Does not infer file identity (e.g. a rename), read paths, or grant authority to open them.
/// </summary>
public static class LocalFileTreeLeafReplacementPlan
{
    public static LocalFileTreeLeafReplacement? TryCreate(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> before,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> after)
    {
        if (before.Count != after.Count || before.Count > LocalFileTreeRemovalPlan.MaxDirectories ||
            !before.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(after.Keys) ||
            !before.TryGetValue("", out var beforeRoot) || !after.TryGetValue("", out var afterRoot) ||
            beforeRoot.Count == 0 || beforeRoot.Count != afterRoot.Count) return null;

        var first = beforeRoot[0];
        if (!Path.IsPathFullyQualified(first.FullPath) ||
            Path.GetDirectoryName(first.FullPath) is not { Length: > 0 } root ||
            !LocalFileTreeAdditionPlan.IsCompleteKnownTree(before, root) ||
            !LocalFileTreeAdditionPlan.IsCompleteKnownTree(after, root)) return null;

        LocalFileTreeLeafReplacement? replacement = null;
        foreach (var (parent, original) in before)
        {
            if (!after.TryGetValue(parent, out var current) || original.Count != current.Count) return null;
            for (var index = 0; index < original.Count; index++)
            {
                if (original[index] == current[index]) continue;
                var previous = original[index];
                var next = current[index];
                if (replacement is not null || previous.IsDirectory || next.IsDirectory ||
                    previous.RelativePath == next.RelativePath || previous.FullPath == next.FullPath)
                    return null;
                replacement = new(parent, index, previous, next);
            }
        }
        return replacement;
    }
}
