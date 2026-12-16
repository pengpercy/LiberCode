using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

/// <summary>Observed workspace totals; no file paths, patch bodies or display rows.
/// Incomplete totals must not be interpreted as a clean working tree.</summary>
public sealed record GitWorkspaceChangeSummary(int? FileCount, long AddedLines, long RemovedLines, bool CountsIncomplete)
{
    public bool IsAvailable => FileCount is not null;
    public bool HasChanges => FileCount is > 0;
}

public sealed partial class GitWorkspaceService
{
    private const int WorkspaceSummaryPathBytes = 2 * 1024 * 1024;
    private const int WorkspaceSummaryFileBytes = 256 * 1024;
    private const int WorkspaceSummaryTotalBytes = 8 * 1024 * 1024;
    private const int WorkspaceSummaryReads = 120;

    private static readonly IReadOnlyDictionary<string, string> WorkspaceSummaryEnvironment =
        new Dictionary<string, string>
        {
            ["LC_ALL"] = "C",
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = "",
            ["GIT_NO_REPLACE_OBJECTS"] = "1"
        };

    public async Task<GitWorkspaceChangeSummary> ReadWorkspaceChangeSummaryAsync(string workingDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_machine.IsRemote || !_machine.IsAbsolute(workingDirectory)) return new(null, 0, 0, true);
        var observed = new GitWorkspaceChangeSummary(null, 0, 0, true);
        try
        {
            // Git can invoke a worktree clean/process filter to produce even
            // numstat. A passive summary is not authority to invoke that filter.
            var filters = await Read(["config", "--get-regexp", @"^filter\..*\.(clean|process)$"], 16 * 1024);
            if (filters.ExitCode != 1 || filters.StdOut.Length != 0 || filters.StdErr.Length != 0) return observed;

            var tracked = await GetTrackedWorkingTreeDiffCoreAsync(workingDirectory, metadataOnly: true, ct,
                pinLocalMetadataHead: true);
            if (!tracked.IsAvailable) return observed;
            long added = 0, removed = 0;
            var partial = false;
            var possibleMoveSource = false;
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in tracked.Entries)
            {
                if (!known.Add(file.RelativePath)) return observed;
                if (file is { Status: "D", IsBinary: false, IsGitLink: false }) possibleMoveSource = true;
                if (file.Status is "U" or "X" or "B" || file.LineCountsUnavailable) partial = true;
                if (file.IsBinary || file.IsGitLink || file.LineCountsUnavailable) continue;
                added += file.AddedLines;
                removed += file.RemovedLines;
            }
            observed = new(known.Count > 0 ? known.Count : null, added, removed, true);

            var files = await Read(["-c", "core.fsmonitor=false", "ls-files", "--others", "--exclude-standard", "-z"],
                WorkspaceSummaryPathBytes);
            if (files.ExitCode != 0 || files.StdErr.Length != 0) return observed;
            var names = _machine.SupportsLosslessLocalOutput
                ? StrictPatchUtf8.GetString(Encoding.Latin1.GetBytes(files.StdOut)) : files.StdOut;
            if ((!_machine.SupportsLosslessLocalOutput && names.Contains('\uFFFD')) ||
                StrictPatchUtf8.GetByteCount(names) > WorkspaceSummaryPathBytes ||
                names.Length > 0 && names[^1] != '\0') return observed;
            if (names.Length == 0) return await RecheckBaselineAsync(new(known.Count, added, removed, partial));
            var prefixRead = await Read(["rev-parse", "--show-prefix"], 8192);
            if (prefixRead.ExitCode != 0 || prefixRead.StdErr.Length != 0) return observed;
            var prefixWire = _machine.SupportsLosslessLocalOutput
                ? StrictPatchUtf8.GetString(Encoding.Latin1.GetBytes(prefixRead.StdOut)) : prefixRead.StdOut;
            if ((!_machine.SupportsLosslessLocalOutput && prefixWire.Contains('\uFFFD')) ||
                StrictPatchUtf8.GetByteCount(prefixWire) > 8192) return observed;
            var prefix = prefixWire.TrimEnd('\r', '\n', '/');
            if (prefix.Length > 0 && !IsReviewGitPath(prefix)) return observed;

            var count = known.Count;
            var reads = 0;
            var remaining = WorkspaceSummaryTotalBytes;
            var sawUntracked = false;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawName in names[..^1].Split('\0'))
            {
                ct.ThrowIfCancellationRequested();
                var nested = rawName.EndsWith('/');
                var relative = nested ? rawName[..^1] : rawName;
                if (!IsReviewGitPath(relative) || !visited.Add(relative)) return observed;
                if (known.Contains(prefix.Length == 0 ? relative : prefix + "/" + relative)) continue;
                count++;
                sawUntracked = true;
                if (nested || ++reads > WorkspaceSummaryReads || remaining == 0)
                {
                    partial = true;
                    continue;
                }
                var counted = await ReadSummaryUntrackedTextAsync(workingDirectory, relative, remaining, ct);
                remaining -= counted.Bytes; // Charge admitted reads even if the file changed or was unreadable.
                if (counted.Lines is { } lines) added += lines;
                else partial = true;
            }

            // The aggregate records observed paths. It does not perform the
            // interactive patch reader's heuristic unstaged move reconciliation.
            return await RecheckBaselineAsync(new(count, added, removed, partial || (possibleMoveSource && sawUntracked)));

            async Task<GitWorkspaceChangeSummary> RecheckBaselineAsync(GitWorkspaceChangeSummary summary)
            {
                if (tracked.BaselineObject is null && !tracked.UsesEmptyTree)
                    return summary with { CountsIncomplete = true };
                var current = await Read(["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], 1024);
                var same = tracked.UsesEmptyTree
                    ? current.ExitCode == 1 && current.StdOut.Length == 0 && current.StdErr.Length == 0
                    : current.ExitCode == 0 && current.StdOut.TrimEnd('\r', '\n') == tracked.BaselineObject;
                return same ? summary : new(null, 0, 0, true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return observed;
        }

        Task<(int ExitCode, string StdOut, string StdErr)> Read(string[] args, int cap) =>
            _machine.RunLosslessLocalOutputAsync(workingDirectory, "git", args, ct, WorkspaceSummaryEnvironment, cap);
    }

    private static async Task<(int Bytes, int? Lines)> ReadSummaryUntrackedTextAsync(string root, string relative,
        int remaining, CancellationToken token)
    {
        var admitted = 0;
        try
        {
            if (WorkspaceFilePreviewRoute.Resolve(relative, root, [root]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } path }) return (admitted, null);
            var file = LocalMediaPreviewSource.CanonicalMediaPath(path);
            var info = new FileInfo(file);
            var size = info.Length;
            if (size > Math.Min(WorkspaceSummaryFileBytes, remaining)) return (admitted, null);
            var modified = info.LastWriteTimeUtc;
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token) is not { } identity)
                return (admitted, null);
            admitted = (int)size;
            var bytes = new byte[admitted];
            await using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 32 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (stream.Length != size) return (admitted, null);
                await stream.ReadExactlyAsync(bytes, token);
                if (await stream.ReadAsync(new byte[1], token) != 0) return (admitted, null);
            }
            if (identity != await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, root, [root], token) ||
                modified != File.GetLastWriteTimeUtc(file)) return (admitted, null);
            if (bytes.AsSpan().Contains((byte)0)) return (bytes.Length, 0);
            var text = StrictPatchUtf8.GetString(bytes).TrimStart('\uFEFF').ReplaceLineEndings("\n");
            var lines = text.AsSpan().Count('\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0);
            return (bytes.Length, lines);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception) { return (admitted, null); }
    }
}
