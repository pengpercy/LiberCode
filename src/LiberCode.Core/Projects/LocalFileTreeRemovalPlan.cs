namespace LiberCode.Core.Projects;

public sealed record LocalFileTreeRemoval(string ParentRelativePath, string SubtreeRelativePath, int ChildIndex, bool IsDirectory = true);

/// <summary>Project one removed directory or leaf from already-owned local listing snapshots. No file operations.</summary>
public static class LocalFileTreeRemovalPlan
{
    public const int MaxDirectories = 256;
    public const int MaxEntries = 4096;

    public static LocalFileTreeRemoval? TryCreate(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> before,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> after)
    {
        if (before.Count > MaxDirectories || after.Count > before.Count ||
            !before.ContainsKey("") || !after.ContainsKey("") ||
            !IsCompleteKnownTree(before) || !IsCompleteKnownTree(after)) return null;
        LocalFileTreeRemoval? removal = null;
        foreach (var (parent, current) in after)
        {
            if (!before.TryGetValue(parent, out var original)) return null;
            if (original.SequenceEqual(current)) continue;
            if (removal is not null || original.Count != current.Count + 1) return null;
            var index = 0;
            while (index < current.Count && original[index] == current[index]) index++;
            var removed = original[index];
            for (var i = index; i < current.Count; i++)
                if (original[i + 1] != current[i]) return null;
            removal = new(parent, removed.RelativePath, index, removed.IsDirectory);
        }
        if (removal is null) return null;
        // A leaf has no owned descendant listing. This is only a model
        // projection for an absent entry, never proof of physical file type
        // or permission to resolve/open/delete any path.
        if (!removal.IsDirectory && before.Count != after.Count) return null;
        var prefix = removal.SubtreeRelativePath + Path.DirectorySeparatorChar;
        foreach (var key in before.Keys)
        {
            var removed = removal.IsDirectory && (key == removal.SubtreeRelativePath || key.StartsWith(prefix, StringComparison.Ordinal));
            if (after.ContainsKey(key) == removed) return null;
        }
        return removal;
    }


    // Bounded deletion-only delta within one retained parent. Already loaded
    // descendants of each removed folder disappear recursively, never by an
    // unqualified name prefix. All surviving listings must be exact.
    public static IReadOnlyList<LocalFileTreeRemoval>? TryCreateSiblingBatch(
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> before,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> after)
    {
        const int maxRemovals = 64;
        if (before.Count > MaxDirectories || after.Count > before.Count ||
            !before.ContainsKey("") || !after.ContainsKey("") ||
            !IsCompleteKnownTree(before) || !IsCompleteKnownTree(after)) return null;
        var removals = new List<LocalFileTreeRemoval>();
        string? changedParent = null;
        foreach (var (parent, current) in after)
        {
            if (!before.TryGetValue(parent, out var original)) return null;
            if (original.SequenceEqual(current)) continue;
            if (changedParent is not null || original.Count <= current.Count) return null;
            changedParent = parent;
            var next = 0;
            for (var index = 0; index < original.Count; index++)
            {
                if (next < current.Count && original[index] == current[next]) { next++; continue; }
                if (removals.Count == maxRemovals) return null;
                var removed = original[index];
                removals.Add(new(parent, removed.RelativePath, index, removed.IsDirectory));
            }
            if (next != current.Count) return null;
        }
        if (removals.Count < 2) return null;
        foreach (var key in before.Keys)
        {
            var removed = removals.Any(item => item.IsDirectory &&
                (key == item.SubtreeRelativePath || key.StartsWith(
                    item.SubtreeRelativePath + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
            if (after.ContainsKey(key) == removed) return null;
        }
        return removals;
    }

    private static bool IsCompleteKnownTree(IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings)
    {
        var entries = 0;
        foreach (var (key, items) in listings)
        {
            if (items.Count > MaxEntries - entries) return false;
            entries += items.Count;
            if (key.Length != 0)
            {
                var split = key.LastIndexOf(Path.DirectorySeparatorChar);
                var parent = split < 0 ? "" : key[..split];
                if (!listings.TryGetValue(parent, out var siblings) ||
                    !siblings.Any(entry => entry.IsDirectory && entry.RelativePath == key)) return false;
            }
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item.Name is "" or "." or ".." or ".git" || item.Name.Length > 4096 ||
                    item.Name.Contains(Path.DirectorySeparatorChar) || item.Name.Contains(Path.AltDirectorySeparatorChar) ||
                    item.Name.Any(char.IsControl) || !Path.IsPathFullyQualified(item.FullPath) ||
                    item.RelativePath != (key.Length == 0 ? item.Name : key + Path.DirectorySeparatorChar + item.Name) ||
                    !unique.Add(item.Name)) return false;
            }
        }
        return true;
    }
}
