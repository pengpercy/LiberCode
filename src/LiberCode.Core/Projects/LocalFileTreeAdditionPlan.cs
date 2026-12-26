namespace LiberCode.Core.Projects;

public sealed record LocalFileTreeAddition(string ParentRelativePath, int ChildIndex,
    IReadOnlyList<LocalFileTreeEntry> Entries);

/// <summary>Projects one contiguous insertion in already-owned, complete Files snapshots. Performs no filesystem operations.</summary>
public static class LocalFileTreeAdditionPlan
{
    public static LocalFileTreeAddition? TryCreate(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> before,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> after)
    {
        if (before.Count != after.Count || before.Count > LocalFileTreeRemovalPlan.MaxDirectories ||
            !before.TryGetValue("", out var beforeRoot) || !after.TryGetValue("", out var afterRoot) ||
            afterRoot.Count == 0) return null;

        var anchor = beforeRoot.Count == 0 ? afterRoot[0] : beforeRoot[0];
        if (!Path.IsPathFullyQualified(anchor.FullPath) ||
            Path.GetDirectoryName(anchor.FullPath) is not { Length: > 0 } root ||
            !IsCompleteKnownTree(before, root) || !IsCompleteKnownTree(after, root))
            return null;

        LocalFileTreeAddition? addition = null;
        foreach (var (parent, current) in after)
        {
            if (!before.TryGetValue(parent, out var original)) return null;
            if (original.Count == current.Count)
            {
                if (!original.SequenceEqual(current)) return null;
                continue;
            }
            if (addition is not null || original.Count > current.Count) return null;

            var count = current.Count - original.Count;
            var index = 0;
            while (index < original.Count && original[index] == current[index]) index++;
            for (var i = index; i < original.Count; i++)
                if (original[i] != current[i + count]) return null;

            // Isolate the bounded insertion from the caller's array. No existing
            // entry or unrelated directory is included in the mutation plan.
            var entries = new LocalFileTreeEntry[count];
            for (var i = 0; i < count; i++) entries[i] = current[index + i];
            addition = new(parent, index, Array.AsReadOnly(entries));
        }
        return addition;
    }

    // A bounded local subset of upstream per-path additions: multiple literal
    // insertion runs in one existing directory or across sibling directories. Return indices in
    // the original listings, so UI can apply from the end without shifting
    // any remaining offsets. No root/newly loaded directory or removal.
    public static IReadOnlyList<LocalFileTreeAddition>? TryCreateSiblingFileBatch(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> before,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> after)
    {
        const int maxRuns = 16, maxNewFiles = 512;
        if (before.Count != after.Count || before.Count > LocalFileTreeRemovalPlan.MaxDirectories ||
            !before.TryGetValue("", out var rootRows) || rootRows.Count == 0 ||
            !Path.IsPathFullyQualified(rootRows[0].FullPath) ||
            Path.GetDirectoryName(rootRows[0].FullPath) is not { Length: > 0 } root ||
            !IsCompleteKnownTree(before, root) || !IsCompleteKnownTree(after, root))
            return null;

        var runs = new List<LocalFileTreeAddition>();
        var changedParents = new HashSet<string>(StringComparer.Ordinal);
        string? sharedParent = null;
        var newFiles = 0;
        foreach (var (parent, current) in after)
        {
            if (!before.TryGetValue(parent, out var original)) return null;
            if (original.SequenceEqual(current)) continue;
            if (parent.Length == 0 || original.Count >= current.Count) return null;
            var ancestor = Path.GetDirectoryName(parent) ?? "";
            sharedParent ??= ancestor;
            if (!string.Equals(ancestor, sharedParent, StringComparison.Ordinal)) return null;
            changedParents.Add(parent);
            var oldIndex = 0;
            for (var at = 0; at < current.Count;)
            {
                if (oldIndex < original.Count && current[at] == original[oldIndex])
                {
                    oldIndex++;
                    at++;
                    continue;
                }
                var first = at;
                while (at < current.Count && (oldIndex == original.Count || current[at] != original[oldIndex]))
                {
                    if (current[at].IsDirectory || ++newFiles > maxNewFiles) return null;
                    at++;
                }
                if (runs.Count == maxRuns) return null;
                var entries = new LocalFileTreeEntry[at - first];
                for (var index = 0; index < entries.Length; index++) entries[index] = current[first + index];
                runs.Add(new(parent, oldIndex, Array.AsReadOnly(entries)));
            }
            if (oldIndex != original.Count) return null;
        }
        // One contiguous run already has the original single-addition path.
        return changedParents.Count >= 2 || changedParents.Count == 1 && runs.Count >= 2
            ? runs.AsReadOnly() : null;
    }

    internal static bool IsCompleteKnownTree(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings, string root)
    {
        var total = 0;
        var loadedParents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (parent, entries) in listings)
        {
            if (entries.Count > LocalFileTreeRemovalPlan.MaxEntries - total) return false;
            total += entries.Count;
            var names = new HashSet<string>(StringComparer.Ordinal);
            LocalFileTreeEntry? previous = null;
            foreach (var entry in entries)
            {
                var name = entry.Name;
                if (name is "" or "." or ".." or ".git" || name.Length > 4096 ||
                    name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar) ||
                    name.Any(char.IsControl) || !names.Add(name)) return false;

                var relative = parent.Length == 0 ? name : parent + Path.DirectorySeparatorChar + name;
                if (entry.RelativePath != relative || !Path.IsPathFullyQualified(entry.FullPath) ||
                    !string.Equals(entry.FullPath, Path.Combine(root, relative), StringComparison.Ordinal) ||
                    previous is not null && FileTreeDisplayOrder.Compare(previous.Name, previous.IsDirectory,
                        name, entry.IsDirectory) >= 0)
                    return false;
                if (entry.IsDirectory) loadedParents.Add(relative);
                previous = entry;
            }
        }

        // Every loaded non-root listing must point to a real directory row
        // within this same snapshot. Children of a new directory stay lazy.
        return listings.Keys.All(parent => parent.Length == 0 || loadedParents.Contains(parent));
    }
}
