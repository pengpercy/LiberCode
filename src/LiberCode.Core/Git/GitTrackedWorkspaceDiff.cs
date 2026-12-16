using System.Globalization;
using System.Text;

namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    // The working tree is relative to its own HEAD (or the unborn empty tree).
    // A range-view hint never changes that baseline; branch comparison is a
    // separate operation, where an invalid selected ref still fails closed.
    public Task<GitWorkspaceFileDiffSnapshot> GetTrackedWorkingTreeDiffAsync(string workingDirectory,
        string? comparisonHint, bool metadataOnly, CancellationToken ct = default) =>
        GetTrackedWorkingTreeDiffCoreAsync(workingDirectory, metadataOnly, ct);

    private async Task<GitWorkspaceFileDiffSnapshot> GetTrackedWorkingTreeDiffCoreAsync(string workingDirectory,
        bool metadataOnly, CancellationToken ct, bool pinLocalMetadataHead = false)
    {
        if (!metadataOnly)
        {
            var (patch, empty, available, baseline) = await ReadUnifiedDiffAsync(workingDirectory, null, true, ct);
            if (!available) return Unavailable();
            var entries = new List<GitFileDiffEntry>();
            ParseMultiFileUnifiedDiff(patch, entries);
            return new(entries.ToArray(), false) { UsesEmptyTree = empty, BaselineObject = baseline, IsIncomplete = true };
        }

        (int code, string data, string _, bool usesEmptyTree, string? baselineObject) result;
        try
        {
            result = await ReadDiffFromHeadAsync(workingDirectory,
                ["--literal-pathspecs", "-c", "core.fsmonitor=false", "diff", "--no-relative", "--no-color", "--no-ext-diff", "--no-textconv",
                    "--find-renames", "--raw", "--numstat", "-z"], [], ct, isMetadata: true,
                pinLocalMetadataHead: pinLocalMetadataHead);
        }
        catch (InvalidDataException) { return Unavailable(); }
        var (code, data, _, usesEmptyTree, baselineObject) = result;
        if (code != 0) return Unavailable();
        if (_machine.SupportsLosslessLocalOutput)
        {
            try { data = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(data)); }
            catch (DecoderFallbackException) { return Unavailable(); }
        }
        else if (pinLocalMetadataHead &&
                 (data.Contains('\uFFFD') || Encoding.UTF8.GetByteCount(data) > 2 * 1024 * 1024))
            return Unavailable();
        if (ParseTrackedMetadata(data) is not { } tracked) return Unavailable();
        return new(tracked, false)
        {
            UsesEmptyTree = usesEmptyTree, BaselineObject = baselineObject, IsIncomplete = true, PatchesDeferred = true
        };

        static GitWorkspaceFileDiffSnapshot Unavailable() => new([], false) { IsAvailable = false };
    }

    private static GitFileDiffEntry[]? ParseTrackedMetadata(string data)
    {
        if (data.Length == 0) return [];
        if (data[^1] != '\0') return null;
        var frames = data.Split('\0');
        var end = frames.Length - 1;
        var descriptors = new Dictionary<(string Path, string? Previous), (string Status, string OldMode, string NewMode)>();
        var cursor = 0;
        while (cursor < end && frames[cursor].StartsWith(':'))
        {
            var header = frames[cursor++][1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (header.Length != 5 || header[4].Length == 0 || cursor >= end) return null;
            var status = header[4][0];
            if (status is not ('A' or 'D' or 'M' or 'R' or 'C' or 'T' or 'U' or 'X' or 'B')) return null;
            var path = frames[cursor++];
            string? previous = null;
            if (status is 'R' or 'C')
            {
                if (cursor >= end) return null;
                previous = path;
                path = frames[cursor++];
            }
            if (path.Length == 0 || previous is { Length: 0 } ||
                !descriptors.TryAdd((path, previous), (status.ToString(), header[0], header[1])))
                return null;
        }

        var result = new List<GitFileDiffEntry>(descriptors.Count);
        while (cursor < end)
        {
            var fields = frames[cursor++].Split('\t', 3);
            if (fields.Length != 3) return null;
            var path = fields[2];
            string? previous = null;
            if (path.Length == 0)
            {
                if (cursor + 1 >= end) return null;
                previous = frames[cursor++];
                path = frames[cursor++];
            }
            if (!descriptors.Remove((path, previous), out var descriptor)) return null;
            var binary = fields[0] == "-" && fields[1] == "-";
            var added = 0;
            var removed = 0;
            if (!binary && (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out added) ||
                            !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out removed)))
                return null;
            result.Add(new(descriptor.Status, path, added, removed, [])
            {
                PreviousPath = previous,
                IsBinary = binary,
                IsGitLink = descriptor.OldMode == "160000" || descriptor.NewMode == "160000",
                IsNowExecutable = (descriptor.OldMode, descriptor.NewMode) switch
                {
                    ("100644", "100755") => true,
                    ("100755", "100644") => false,
                    _ => null
                }
            });
        }
        return descriptors.Count == 0 ? result.ToArray() : null;
    }
}
