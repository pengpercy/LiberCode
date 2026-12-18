using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Projects;

/// <summary>Tracks admitted scans for one Files tree. Run by the native UI owner, not shared across projects.</summary>
public sealed class LocalFileTreeReadSequence
{
    private long _requested;
    private long _reading;

    public bool IsPending => _reading != 0;

    // A zero return means that the active read will absorb this request.
    public long Request()
    {
        _requested++;
        if (_reading != 0) return 0;
        return _reading = _requested;
    }

    // Publish only a scan for the latest request. If anything changed while
    // this scan was running, admit exactly one new read for all those changes.
    public (bool Publish, long Next) Complete(long read)
    {
        if (read == 0 || _reading != read) return (false, 0);
        if (_requested != _reading) return (false, _reading = _requested);
        _reading = 0;
        return (true, 0);
    }
}

public sealed record LocalFileTreeEntry(string Name, string FullPath, string RelativePath, bool IsDirectory);

public sealed record LocalFileTreeRefreshListing(
    IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> Listings,
    bool HasOverBudgetLoadedDirectory);

public static class LocalFileTreeListing
{
    public const int MaximumDirectoryEntries = 4096;
    private const int MaxIgnoreBytes = 64 * 1024;
    private const int MaxIgnoreLines = 4096;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // A lightweight local-only fallback for search captions. The exact Git
    // ignore decoration of normal Files remains a separate owned operation.
    public static async Task<HashSet<string>> ReadTopLevelIgnoreNamesAsync(string root, CancellationToken token)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(root) || root.StartsWith("//", StringComparison.Ordinal) ||
                root.StartsWith(@"\\", StringComparison.Ordinal)) return names;
            var path = Path.Combine(root, ".gitignore");
            var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token)
                .ConfigureAwait(false);
            if (identity is null) return names;
            var file = LocalMediaPreviewSource.CanonicalMediaPath(path);
            var info = new FileInfo(file);
            var length = info.Length;
            var modified = info.LastWriteTimeUtc;
            if (length > MaxIgnoreBytes) return names;
            token.ThrowIfCancellationRequested();

            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length != length) return names;
            var bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], token).ConfigureAwait(false) != 0 ||
                identity != await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token).ConfigureAwait(false) ||
                modified != File.GetLastWriteTimeUtc(file)) return names;

            // Both bytes and logical lines are bounded. A partial or oversized
            // file supplies no fallback names, rather than incomplete guesses.
            using var reader = new StringReader(StrictUtf8.GetString(bytes).TrimStart('\uFEFF'));
            var lines = 0;
            while (reader.ReadLine() is { } raw)
            {
                token.ThrowIfCancellationRequested();
                if (++lines > MaxIgnoreLines)
                {
                    names.Clear();
                    return names;
                }
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;
                line = line.TrimStart('/').TrimEnd('/');
                if (!line.Contains('/') && !line.Contains('*') && !line.Contains('?'))
                    names.Add(line);
            }
        }
        catch (Exception error) when (IsFileReadError(error) || error is System.ComponentModel.Win32Exception)
        {
            names.Clear();
        }
        return names;
    }

    public static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Read(string root,
        IReadOnlySet<string> loadedDirectories, CancellationToken token) =>
        ReadCore(root, loadedDirectories, token, boundLoadedChildren: false, out _);

    // Applying the existing lazy expansion cap during a refresh must neither
    // return a partial tree nor change legacy root enumeration or reveal.
    public static LocalFileTreeRefreshListing ReadForRefresh(string root,
        IReadOnlySet<string> loadedDirectories, CancellationToken token)
    {
        var listings = ReadCore(root, loadedDirectories, token, boundLoadedChildren: true, out var overBudget);
        token.ThrowIfCancellationRequested();
        return new(listings, overBudget);
    }

    private static Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> ReadCore(string root,
        IReadOnlySet<string> loadedDirectories, CancellationToken token, bool boundLoadedChildren,
        out bool overBudget)
    {
        overBudget = false;
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> result = new(StringComparer.Ordinal);
        var pending = new Queue<(string Full, string Relative)>();
        pending.Enqueue((root, ""));
        while (pending.TryDequeue(out var directory))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                // Never recursively refresh an alias. The separately opened
                // project root keeps its existing File tree entry behavior.
                if (directory.Relative.Length != 0 && !IsOrdinaryDirectory(directory.Full)) continue;
                var entries = boundLoadedChildren && directory.Relative.Length != 0
                    ? ReadDirectory(root, directory.Full, token, MaximumDirectoryEntries)
                    : ReadDirectory(root, directory.Full, token);
                result.Add(directory.Relative, entries);
                foreach (var entry in entries)
                {
                    if (entry.IsDirectory && loadedDirectories.Contains(entry.RelativePath))
                        pending.Enqueue((entry.FullPath, entry.RelativePath));
                }
            }
            catch (InvalidDataException) when (boundLoadedChildren && directory.Relative.Length != 0)
            {
                // The bounded reader uses InvalidDataException only for its
                // raw entry limit. Do not publish earlier partial listings.
                token.ThrowIfCancellationRequested();
                overBudget = true;
                result.Clear();
                return result;
            }
            catch (Exception error) when (IsFileReadError(error))
            {
                // A disappeared/inaccessible child is not a loaded subtree.
            }
        }
        return result;
    }

    public static IReadOnlyList<LocalFileTreeEntry> ReadDirectory(string root, string directory, CancellationToken token) =>
        ReadDirectoryCore(root, directory, token, null);

    /// <summary>Reads one complete directory snapshot, refusing instead of returning a truncated listing.</summary>
    public static IReadOnlyList<LocalFileTreeEntry> ReadDirectory(string root, string directory, CancellationToken token,
        int maximumEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumEntries);
        token.ThrowIfCancellationRequested();
        return ReadDirectoryCore(root, directory, token, maximumEntries).AsReadOnly();
    }

    private static List<LocalFileTreeEntry> ReadDirectoryCore(string root, string directory, CancellationToken token,
        int? remaining)
    {
        List<LocalFileTreeEntry> entries = [];
        foreach (var full in Directory.EnumerateFileSystemEntries(directory))
        {
            token.ThrowIfCancellationRequested();
            if (remaining is int budget)
            {
                if (budget == 0) throw new InvalidDataException("The directory listing exceeds its entry limit.");
                remaining = budget - 1; // Filtered entries still consume enumeration budget.
            }
            var name = Path.GetFileName(full);
            if (string.IsNullOrEmpty(name) || name == ".git") continue;
            entries.Add(new(name, full, Path.GetRelativePath(root, full), Directory.Exists(full)));
        }
        entries.Sort((left, right) => FileTreeDisplayOrder.Compare(left.Name, left.IsDirectory, right.Name, right.IsDirectory));
        return entries;
    }

    private static bool IsOrdinaryDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            (attributes & FileAttributes.Directory) != 0;
    }

    private static bool IsFileReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
