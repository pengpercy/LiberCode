using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    private const int UnstagedRenameCandidatesPerSide = 16;
    private const int UnstagedRenameMaximumBytes = 128 * 1024;

    // An observation of a unique unstaged move, not a Git mutation: never create
    // intent-to-add entries, write objects, or "fix" ambiguous user state.
    private async Task<bool> TryCoalesceUnstagedRenamesAsync(string directory, string baseline, string prefix,
        List<GitFileDiffEntry> entries, int trackedCount, CancellationToken token)
    {
        if (!_machine.SupportsLosslessLocalOutput || !IsFullObjectId(baseline)) return false;
        var oldRows = entries.Take(trackedCount).Where(row => row is { Status: "D", IsGitLink: false, IsBinary: false } &&
            IsReviewGitPath(row.RelativePath)).Take(UnstagedRenameCandidatesPerSide + 1).ToArray();
        var newRows = entries.Skip(trackedCount).Where(row =>
            row is { Status: "A", PathIsWorkingDirectoryRelative: true, IsGitLink: false, LineCountsUnavailable: false } &&
            IsReviewGitPath(row.RelativePath)).Take(UnstagedRenameCandidatesPerSide + 1).ToArray();
        if (oldRows.Length is 0 or > UnstagedRenameCandidatesPerSide ||
            newRows.Length is 0 or > UnstagedRenameCandidatesPerSide) return false;

        try
        {
            if (await GetRepositoryRootAsync(directory, token) is not { } checkout) return false;
            var known = new HashSet<string>(entries.Take(trackedCount).Select(row => row.RelativePath), StringComparer.Ordinal);
            if (known.Count != trackedCount || !await NoConflicts(checkout)) return false;
            var removed = new List<(GitFileDiffEntry Row, string Full, string Index, byte[] Bytes)>();
            foreach (var row in oldRows)
            {
                if (WorkspaceFilePreviewRoute.Resolve(row.RelativePath, checkout, [directory])
                    is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full }) continue;
                if (!MissingOrdinaryLeaf(full) || await IndexEntry(checkout, row.RelativePath) is not { } index ||
                    await ReadReviewBaseBlobAsync(checkout, baseline, row.RelativePath, token, UnstagedRenameMaximumBytes, expectedMode: index[..6]) is
                        not { Length: > 0 } bytes || bytes.AsSpan().Contains((byte)0) ||
                    !index.EndsWith(GitBlobId(bytes, baseline.Length), StringComparison.Ordinal)) return false;
                removed.Add((row, full, index, bytes));
            }
            if (removed.Count == 0) return false;

            var added = new List<(GitFileDiffEntry Row, string Relative, string Full, RenameCandidate Candidate)>();
            foreach (var row in newRows)
            {
                var relative = prefix.Length == 0 ? row.RelativePath : prefix + "/" + row.RelativePath;
                if (!IsReviewGitPath(relative) || !known.Add(relative) ||
                    WorkspaceFilePreviewRoute.Resolve(relative, checkout, [directory])
                        is not { Kind: WorkspaceFilePreviewKind.File, Path: { } full } ||
                    await ReadRenameCandidateAsync(full, directory, token) is not { } candidate ||
                    await IndexEntry(checkout, relative) is not "") return false;
                added.Add((row, relative, full, candidate));
            }

            var matches = new List<(int Source, int Destination)>();
            for (var i = 0; i < removed.Count; i++)
            for (var j = 0; j < added.Count; j++)
                if (removed[i].Bytes.AsSpan().SequenceEqual(added[j].Candidate.Bytes))
                    matches.Add((i, j));
            var bySource = matches.ToLookup(match => match.Source);
            var byDestination = matches.ToLookup(match => match.Destination);
            var replacements = new List<(GitFileDiffEntry Old, GitFileDiffEntry Addition, GitFileDiffEntry Rename)>();
            foreach (var (source, destination) in matches)
            {
                // Same bytes in two candidate paths is not evidence of which file moved,
                // even if modes narrow the possibilities.
                if (bySource[source].Count() != 1 || byDestination[destination].Count() != 1) continue;
                var before = removed[source];
                var after = added[destination];
                if (!before.Index.StartsWith(after.Candidate.Mode + " ", StringComparison.Ordinal)) continue;
                if (!MissingOrdinaryLeaf(before.Full) || await IndexEntry(checkout, before.Row.RelativePath) != before.Index ||
                    await IndexEntry(checkout, after.Relative) is not "" ||
                    await ReadRenameCandidateAsync(after.Full, directory, token) is not { } current ||
                    current.Identity != after.Candidate.Identity || current.Mode != after.Candidate.Mode ||
                    !current.Bytes.AsSpan().SequenceEqual(before.Bytes)) return false;
                replacements.Add((before.Row, after.Row, new("R", after.Relative, 0, 0, [])
                {
                    PreviousPath = before.Row.RelativePath
                }));
            }
            if (replacements.Count == 0 || !await NoConflicts(checkout)) return false;
            token.ThrowIfCancellationRequested();
            foreach (var (old, addition, rename) in replacements)
            {
                entries[entries.IndexOf(old)] = rename;
                entries.Remove(addition);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            // A missing path or a read error must not turn two observations into a rename.
            return false;
        }

        async Task<bool> NoConflicts(string checkout)
        {
            var checkedIndex = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "ls-files", "--unmerged", "-z"], token, SafeRenameReads, 4096);
            return checkedIndex.ExitCode == 0 && checkedIndex.StdOut.Length == 0;
        }

        async Task<string?> IndexEntry(string checkout, string path)
        {
            var indexed = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "ls-files", "--stage", "-z", "--", path], token, SafeRenameReads, 4096);
            if (indexed.ExitCode != 0) return null;
            if (indexed.StdOut.Length == 0) return "";
            var frames = StrictPatchUtf8.GetString(Encoding.Latin1.GetBytes(indexed.StdOut)).Split('\0');
            if (frames is not [var frame, ""]) return null;
            var at = frame.IndexOf('\t');
            if (at < 0 || frame[(at + 1)..] != path ||
                frame[..at].Split(' ') is not [var mode, var blob, "0"] || mode is not ("100644" or "100755") ||
                blob.Length != baseline.Length || !IsFullObjectId(blob)) return null;
            return mode + " " + blob;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> SafeRenameReads = new Dictionary<string, string>
    {
        ["LC_ALL"] = "C",
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_NO_LAZY_FETCH"] = "1",
        ["GIT_ALLOW_PROTOCOL"] = "",
        ["GIT_NO_REPLACE_OBJECTS"] = "1"
    };

    private static string GitBlobId(byte[] bytes, int objectIdLength)
    {
        using var hash = IncrementalHash.CreateHash(objectIdLength == 40 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\0"));
        hash.AppendData(bytes);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static bool MissingOrdinaryLeaf(string path)
    {
        path = LocalMediaPreviewSource.CanonicalMediaPath(path);
        // Reuse the ordinary-component check on the actual parent chain. The
        // removed leaf may not exist; a dangling link is not a deletion.
        if (!LocalPdfPreviewSource.IsLocalMount(path) || !OrdinaryParent(path)) return false;
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return new FileInfo(path).LinkTarget is null; }

        static bool OrdinaryParent(string leaf)
        {
            for (var parent = Path.GetDirectoryName(leaf); parent is not null; parent = Path.GetDirectoryName(parent))
                if ((File.GetAttributes(parent) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) !=
                    FileAttributes.Directory) return false;
            return true;
        }
    }

    private sealed record RenameCandidate(string Mode, string Identity, byte[] Bytes);

    private static async Task<RenameCandidate?> ReadRenameCandidateAsync(string path, string directory, CancellationToken token)
    {
        path = LocalMediaPreviewSource.CanonicalMediaPath(path);
        if (!LocalPdfPreviewSource.IsLocalMount(path) || !LocalPdfPreviewSource.HasOrdinaryComponents(path) ||
            await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token) is not { } identity ||
            WorkspaceFilePreviewRoute.Resolve(path, LocalMediaPreviewSource.CanonicalMediaPath(directory),
                [LocalMediaPreviewSource.CanonicalMediaPath(directory)]).Kind != WorkspaceFilePreviewKind.File) return null;

        var info = new FileInfo(path);
        var size = info.Length;
        if (size is <= 0 or > UnstagedRenameMaximumBytes) return null;
        var modified = info.LastWriteTimeUtc;
        var mode = GetMode(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != size) return null;
        var bytes = new byte[(int)size];
        await input.ReadExactlyAsync(bytes, token);
        if (input.ReadByte() != -1 || !LocalPdfPreviewSource.HasOrdinaryComponents(path) ||
            identity != await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token) ||
            modified != File.GetLastWriteTimeUtc(path) || mode != GetMode(path) || bytes.AsSpan().Contains((byte)0)) return null;
        token.ThrowIfCancellationRequested();
        return new(mode, identity, bytes);

        static string GetMode(string file) => (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) &&
            (File.GetUnixFileMode(file) & UnixFileMode.UserExecute) != 0 ? "100755" : "100644";
    }
}
