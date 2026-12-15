namespace LiberCode.Core.Preview;

/// <summary>Virtual labels over a bounded immutable ZIP inventory, never OS paths.</summary>
public sealed class LocalZipTree
{
    private sealed record Node(string Path, string Label, LocalArchiveEntry? Entry)
    {
        public Dictionary<(string Name, bool Directory), Node> Children { get; } = [];
        public int Files { get; set; }
    }

    private readonly Node _root = new("", "", null);

    public LocalZipTree(LocalArchivePreview archive)
    {
        if (!archive.IsZip) throw new ArgumentException("A ZIP inventory is required.", nameof(archive));
        foreach (var entry in archive.Entries)
        {
            var current = _root;
            var parts = entry.Path.TrimEnd('/').Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                var directory = i < parts.Length - 1 || entry.Directory;
                var key = (part, directory);
                if (!current.Children.TryGetValue(key, out var child))
                {
                    var path = current.Path.Length == 0 ? part : current.Path + "/" + part;
                    current.Children[key] = child = new(path, part, directory ? null : entry);
                }
                if (!entry.Directory) child.Files++;
                current = child;
            }
        }
    }

    public IReadOnlyList<LocalArchiveBrowserRow> Rows(IReadOnlySet<string> collapsed, string query)
    {
        var rows = new List<LocalArchiveBrowserRow>();
        var match = query.Trim();
        foreach (var child in Ordered(_root)) Append(child, 0, rows, collapsed, match);
        return rows;
    }

    private static IEnumerable<Node> Ordered(Node parent) => parent.Children.Values
        .OrderBy(node => node.Entry is not null).ThenBy(node => node.Label, StringComparer.Ordinal);

    private static void Append(Node node, int depth, List<LocalArchiveBrowserRow> rows, IReadOnlySet<string> collapsed, string query)
    {
        var indent = Math.Min(20, depth) * 12;
        if (node.Entry is { } entry)
        {
            if (query.Length == 0 || entry.Path.Contains(query, StringComparison.OrdinalIgnoreCase))
                rows.Add(new(node.Path, null, entry) { Caption = node.Label, Indent = indent });
            return;
        }

        var label = node.Label;
        while (node.Children.Count == 1 && node.Children.Values.First() is { Entry: null } only)
        {
            node = only;
            label += "/" + node.Label;
        }
        var parts = label.Split('/');
        var prefix = parts.Length > 3 ? $"{parts[0]}/…/{parts[^2]}/"
            : parts.Length == 1 ? "" : string.Join('/', parts[..^1]) + "/";
        var closed = query.Length == 0 && collapsed.Contains(node.Path);
        var start = rows.Count;
        if (!closed)
            foreach (var child in Ordered(node)) Append(child, depth + 1, rows, collapsed, query);
        if (query.Length != 0 && rows.Count == start) return;
        rows.Insert(start, new(node.Path, node.Path, null)
        {
            Caption = parts[^1], CaptionPrefix = prefix, FileCount = node.Files,
            Indent = indent, Disclosure = closed ? "▸ " : "▾ "
        });
    }
}
