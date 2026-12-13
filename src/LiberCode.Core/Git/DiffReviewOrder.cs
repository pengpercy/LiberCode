namespace LiberCode.Core.Git;

/// <summary>Keep a directory's loaded changes together at its first position in the review.</summary>
public static class DiffReviewOrder
{
    public static IReadOnlyList<T> GroupByDirectory<T>(IReadOnlyList<T> rows, Func<T, string> pathOf) where T : class
    {
        if (rows.Count < 2) return rows;
        var root = new Folder<T>();
        foreach (var row in rows)
        {
            var folder = root;
            // These are Git display segments, not paths to resolve on this machine.
            var path = pathOf(row);
            for (int start = 0, slash; (slash = path.IndexOf('/', start)) >= 0; start = slash + 1)
            {
                var segment = path[start..slash];
                if (!folder.Directories.TryGetValue(segment, out var child))
                {
                    child = new();
                    folder.Directories.Add(segment, child);
                    folder.Items.Add((child, null));
                }
                folder = child;
            }
            // Only directories coalesce. A delete and an add can share a spelling.
            folder.Items.Add((null, row));
        }

        var result = new List<T>(rows.Count);
        var pending = new Stack<(Folder<T> Folder, int Index)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var cursor))
        {
            if (cursor.Index == cursor.Folder.Items.Count) continue;
            var (child, row) = cursor.Folder.Items[cursor.Index];
            pending.Push((cursor.Folder, cursor.Index + 1));
            if (child is null) result.Add(row!);
            else pending.Push((child, 0));
        }
        return result;
    }

    private sealed class Folder<T> where T : class
    {
        internal readonly Dictionary<string, Folder<T>> Directories = new(StringComparer.Ordinal);
        internal readonly List<(Folder<T>? Directory, T? File)> Items = [];
    }
}
