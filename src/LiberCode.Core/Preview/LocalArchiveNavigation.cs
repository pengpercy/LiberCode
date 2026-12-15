namespace LiberCode.Core.Preview;

public sealed record LocalArchiveBrowserRow(string Path, string? FolderKey, LocalArchiveEntry? Entry)
{
    public string AutomationId => $"InspectorArchiveRow:{Path}";
    public string CaptionPrefix { get; init; } = "";
    public string Caption { get; init; } = Path;
    public int FileCount { get; init; }
    public int Indent { get; init; }
    public string Disclosure { get; init; } = "";
    public bool HasDisclosure => Disclosure.Length != 0;
    public bool HasCaptionPrefix => CaptionPrefix.Length != 0;
    public string DirectoryCount => IsDirectory && Disclosure.Length != 0
        ? FileCount.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
    public bool IsDirectory => FolderKey is not null;
    public int? Size => Entry?.Size;
    public DateTimeOffset? Modified => Entry?.Modified;
}

/// <summary>Projects archive labels only. Keys in this tree are not OS paths or extraction destinations.</summary>
public static class LocalArchiveNavigation
{
    public static IReadOnlyList<LocalArchiveBrowserRow> ReadChildren(LocalArchivePreview archive, string folder)
    {
        var rows = new List<LocalArchiveBrowserRow>();
        var folderLabels = new HashSet<string>(StringComparer.Ordinal);
        var hasHierarchy = false;
        var prefix = folder.Length == 0 ? "" : folder + "/";
        foreach (var entry in archive.Entries)
        {
            if (LabelPath(entry.Path) is not { Length: > 0 } labels) continue;
            hasHierarchy |= labels.Contains('/') || entry.Directory;
            if (!labels.StartsWith(prefix, StringComparison.Ordinal) || labels.Length == prefix.Length) continue;
            var relative = labels[prefix.Length..];
            var slash = relative.IndexOf('/');
            var label = slash < 0 ? relative : relative[..slash];
            if (slash >= 0 || entry.Directory)
            {
                if (folderLabels.Add(label)) rows.Add(new(label, prefix + label, null));
            }
            else
            {
                // Duplicate normalized leaf captions remain separate and
                // open the original entry object and exact raw member key.
                rows.Add(new(label, null, entry));
            }
        }
        // Flat archives keep their existing on-disk order. In the browser
        // hierarchy use deterministic captions, stable among equal labels.
        return hasHierarchy ? rows.OrderByDescending(row => row.IsDirectory)
            .ThenBy(row => row.Path, StringComparer.Ordinal).ToArray() : rows.ToArray();
    }

    private static string? LabelPath(string stored)
    {
        if (stored.Contains('\\')) return null;
        var parts = stored.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Contains("..", StringComparer.Ordinal)) return null;
        return string.Join('/', parts.Where(part => part != "."));
    }
}
