using System.Globalization;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public sealed record GitCommitReview(string Checkout, string Base, string Head, string Patch, IReadOnlyList<GitFileDiffEntry> Files)
{
    public bool PatchesDeferred { get; init; }
}
public sealed record GitCommitFileReview(string Patch, GitDiffFileVersions? Versions);

public sealed partial class GitWorkspaceService
{
    private const int MaximumCommitPatchBytes = 2 * 1024 * 1024;
    private const int MaximumCommitObjectBytes = 128 * 1024;

    private static readonly IReadOnlyDictionary<string, string> CommitReviewEnvironment = new Dictionary<string, string>
    {
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_NO_LAZY_FETCH"] = "1",
        ["GIT_NO_REPLACE_OBJECTS"] = "1",
        ["GIT_ALLOW_PROTOCOL"] = ""
    };

    public Task<GitCommitReview?> ReadCommitReviewAsync(string directory, string commit, CancellationToken token) =>
        ReadCommitReviewAsync(directory, commit, token, metadataOnly: false);

    public Task<GitCommitReview?> ReadCommitReviewMetadataAsync(string directory, string commit, CancellationToken token) =>
        ReadCommitReviewAsync(directory, commit, token, metadataOnly: true);

    private async Task<GitCommitReview?> ReadCommitReviewAsync(string directory, string commit, CancellationToken token, bool metadataOnly)
    {
        var pair = await ReadCommitReviewPairAsync(directory, commit, token);
        if (pair is not { } selection) return null;
        var prefix = await GetRepositoryPrefixAsync(directory, token);
        if (prefix is null) return null;
        string[] paths = prefix.Length == 0 ? Array.Empty<string>() : [prefix];
        if (selection.IsRoot)
        {
            var files = await ReadRootCommitMetadataAsync(selection.Checkout, selection.Base, selection.Head, paths, token);
            if (files is null) return null;
            var rootPatch = metadataOnly ? string.Empty :
                await ReadCommitPatchAsync(selection.Checkout, selection.Base, selection.Head, paths, token);
            if (rootPatch is null) return null;
            return new(selection.Checkout, selection.Base, selection.Head, rootPatch,
                files.Where(file => IsInCommitReviewScope(file.RelativePath, selection.Checkout, directory)).ToArray())
                { PatchesDeferred = metadataOnly };
        }

        // The dedicated root list is not a different interpretation of ordinary history.
        if (metadataOnly) return null;
        var patch = await ReadCommitPatchAsync(selection.Checkout, selection.Base, selection.Head, paths, token);
        if (patch is null) return null;
        var entries = new List<GitFileDiffEntry>();
        ParseMultiFileUnifiedDiff(patch, entries);
        var links = await ReadCommitGitLinksAsync(selection.Checkout, selection.Base, selection.Head, paths, token);
        return new(selection.Checkout, selection.Base, selection.Head, patch, entries
            .Where(entry => IsInCommitReviewScope(entry.RelativePath, selection.Checkout, directory))
            .Select(entry => links is not null && links.TryGetValue(entry.RelativePath, out var link)
                ? entry with { IsGitLink = true, GitLinkRevisions = link } : entry)
            .ToArray());
    }

    public async Task<GitCommitFileReview?> ReadCommitReviewFileAsync(string directory, GitCommitReview review,
        GitFileDiffEntry file, CancellationToken token)
    {
        if (!review.Files.Contains(file) ||
            await ReadCommitReviewPairAsync(directory, review.Head, token) is not { } selection ||
            !_machine.SamePath(selection.Checkout, review.Checkout) || selection.Base != review.Base ||
            !IsInCommitReviewScope(file.RelativePath, selection.Checkout, directory)) return null;

        var previous = file.PreviousPath ?? file.RelativePath;
        if (!IsInCommitReviewScope(previous, selection.Checkout, directory)) return null;
        var patch = await ReadCommitPatchAsync(selection.Checkout, selection.Base, selection.Head,
            previous == file.RelativePath ? [file.RelativePath] : [previous, file.RelativePath], token);
        if (patch is null || SelectCommitReviewPatchSection(patch, file) is not { } selectedPatch) return null;
        if (file.IsBinary || file.IsGitLink) return new(selectedPatch, null);

        byte[]? old = file.Status == "A" ? [] : await ReadReviewBaseBlobAsync(selection.Checkout, selection.Base, previous, token);
        byte[]? next = file.Status == "D" ? [] : await ReadReviewBaseBlobAsync(selection.Checkout, selection.Head, file.RelativePath, token);
        if (old is null || next is null) return new(selectedPatch, null);
        try { return new(selectedPatch, new(PreviewTextDecoder.Decode(old).Text, PreviewTextDecoder.Decode(next).Text)); }
        catch (InvalidDataException) { return new(selectedPatch, null); }
    }

    // A literal Git pathspec can still match descendants when a rename source
    // becomes a directory. Publish only the unique selected destination section.
    internal static string? SelectCommitReviewPatchSection(string patch, GitFileDiffEntry file)
    {
        const string header = "diff --git ";
        if (patch.Length == 0 || !patch.StartsWith(header, StringComparison.Ordinal)) return null;

        var parsed = new List<GitFileDiffEntry>(1);
        string? selected = null;
        for (var start = 0; start < patch.Length;)
        {
            var next = patch.IndexOf("\n" + header, start, StringComparison.Ordinal);
            var end = next < 0 ? patch.Length : next + 1;
            var section = patch[start..end];
            parsed.Clear();
            ParseMultiFileUnifiedDiff(section, parsed);
            if (parsed.Count != 1) return null;
            var row = parsed[0];
            if (string.Equals(row.RelativePath, file.RelativePath, StringComparison.Ordinal))
            {
                if (selected is not null || row.Status != file.Status ||
                    !string.Equals(row.PreviousPath, file.PreviousPath, StringComparison.Ordinal)) return null;
                selected = section;
            }
            start = end;
        }

        return selected;
    }

    private async Task<(string Checkout, string Base, string Head, bool IsRoot)?> ReadCommitReviewPairAsync(
        string directory, string commit, CancellationToken token)
    {
        // Full local commit IDs only: no symbolic expressions, provider lookups
        // or network access, and no implicit fallback to currently checked out files.
        if (!_machine.SupportsLosslessLocalOutput || !IsFullObjectId(commit) ||
            await GetRepositoryRootAsync(directory, token) is not { } checkout) return null;
        var exact = await RunReadOnlyComparisonAsync(checkout,
            ["rev-parse", "--verify", "--end-of-options", commit + "^{commit}"], token);
        var head = exact.StdOut.TrimEnd('\r', '\n');
        if (exact.ExitCode != 0 || !string.Equals(commit, head, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            // A revision walk can honor shallow/graft metadata. Read the
            // stored commit header for the actual immutable first parent.
            var obj = await _machine.RunLosslessLocalOutputAsync(checkout, "git", ["cat-file", "commit", head],
                token, CommitReviewEnvironment, MaximumCommitObjectBytes);
            var treeEnd = obj.StdOut.IndexOf('\n');
            var parentEnd = treeEnd < 0 ? -1 : obj.StdOut.IndexOf('\n', treeEnd + 1);
            if (obj.ExitCode != 0 || treeEnd < 0 || parentEnd < 0 ||
                !obj.StdOut.StartsWith("tree ", StringComparison.Ordinal)) return null;
            var tree = obj.StdOut[5..treeEnd];
            if (!IsFullObjectId(tree) || tree.Length != head.Length) return null;
            var owner = obj.StdOut[(treeEnd + 1)..parentEnd];
            if (owner.StartsWith("parent ", StringComparison.Ordinal))
            {
                var parent = owner[7..];
                if (!IsFullObjectId(parent) || parent.Length != head.Length) return null;
                var present = await _machine.RunAsync(checkout, "git", ["cat-file", "-e", parent + "^{commit}"],
                    token, environment: CommitReviewEnvironment);
                return present.ExitCode == 0 ? (checkout, parent, head, false) : null;
            }
            if (!owner.StartsWith("author ", StringComparison.Ordinal)) return null;
            // Compute the object name in the repository's own format without writing an object.
            var empty = await _machine.RunAsync(checkout, "git", ["hash-object", "-t", "tree", "--stdin"],
                token, input: "", environment: CommitReviewEnvironment);
            var baseline = empty.StdOut.TrimEnd('\r', '\n');
            return empty.ExitCode == 0 && IsFullObjectId(baseline) && baseline.Length == head.Length
                ? (checkout, baseline, head, true) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private async Task<Dictionary<string, GitDiffGitLinkRevisions>?> ReadCommitGitLinksAsync(
        string checkout, string parent, string head, string[] paths, CancellationToken token)
    {
        try
        {
            var result = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-relative",
                 "--find-renames", "--submodule=short", "--ignore-submodules=none", "--raw", "--no-abbrev", "-z",
                 parent, head, "--", .. paths], token, CommitReviewEnvironment, MaximumCommitPatchBytes);
            if (result.ExitCode != 0) return null;
            var links = new Dictionary<string, GitDiffGitLinkRevisions>(StringComparer.Ordinal);
            if (result.StdOut.Length == 0) return links;
            var fields = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(result.StdOut)).Split('\0');
            if (fields[^1].Length != 0) return null;
            for (var i = 0; i < fields.Length - 1;)
            {
                token.ThrowIfCancellationRequested();
                var header = fields[i++].Split(' ');
                if (header is not [var oldMode, var newMode, var oldOid, var newOid, var status] ||
                    oldMode.Length != 7 || oldMode[0] != ':' || newMode.Length != 6 ||
                    status.Length == 0 || i >= fields.Length - 1) return null;
                var path = fields[i++];
                if (status[0] is 'R' or 'C')
                {
                    if (i >= fields.Length - 1) return null;
                    path = fields[i++]; // The patch row is keyed by the destination.
                }
                var oldLink = oldMode == ":160000";
                var newLink = newMode == "160000";
                if (!oldLink && !newLink) continue;
                if (path.Length == 0 || oldLink && !IsImmutableLink(oldOid) || newLink && !IsImmutableLink(newOid) ||
                    !links.TryAdd(path, new(oldLink ? oldOid : null, newLink ? newOid : null))) return null;
            }
            return links;
        }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException) { return null; }

        bool IsImmutableLink(string oid) => oid.Length == head.Length && IsFullObjectId(oid) && oid.Any(c => c != '0');
    }

    private async Task<IReadOnlyList<GitFileDiffEntry>?> ReadRootCommitMetadataAsync(string checkout,
        string empty, string head, string[] paths, CancellationToken token)
    {
        try
        {
            var result = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames",
                 "--no-relative", "--submodule=short", "--ignore-submodules=none", "--raw", "--no-abbrev",
                 "--numstat", "-z", empty, head, "--", .. paths], token, CommitReviewEnvironment, MaximumCommitPatchBytes);
            if (result.ExitCode != 0) return null;
            if (result.StdOut.Length == 0) return Array.Empty<GitFileDiffEntry>();
            // Preserve spaces, Unicode and punctuation in filenames; neither raw nor numstat is split on a path's spaces.
            var fields = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(result.StdOut)).Split('\0');
            if (fields[^1].Length != 0) return null;
            var modes = new Dictionary<string, string>(StringComparer.Ordinal);
            var i = 0;
            while (i < fields.Length - 1 && fields[i].StartsWith(':'))
            {
                token.ThrowIfCancellationRequested();
                if (i + 1 >= fields.Length - 1 ||
                    fields[i].Split(' ') is not [":000000", var mode, _, _, "A"] ||
                    !modes.TryAdd(fields[i + 1], mode)) return null;
                i += 2;
            }
            var entries = new List<GitFileDiffEntry>(modes.Count);
            for (; i < fields.Length - 1; i++)
            {
                token.ThrowIfCancellationRequested();
                if (fields[i].Split('\t', 3) is not [var plus, var minus, var path] || !modes.Remove(path, out var mode))
                    return null;
                var binary = plus == "-" && minus == "-";
                var added = 0;
                if (!binary && (!int.TryParse(plus, NumberStyles.None, CultureInfo.InvariantCulture, out added) || minus != "0"))
                    return null;
                entries.Add(new("A", path, added, 0, Array.Empty<GitFileDiffLine>())
                    { IsBinary = binary, IsGitLink = mode == "160000" });
            }
            return modes.Count == 0 ? entries : null;
        }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException) { return null; }
    }

    private async Task<string?> ReadCommitPatchAsync(string checkout, string firstParent, string head,
        string[] paths, CancellationToken token)
    {
        try
        {
            var patch = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "-c", "core.quotepath=false", "-c", "diff.suppressBlankEmpty=false",
                 "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--find-renames", "--no-relative",
                 "--src-prefix=a/", "--dst-prefix=b/", "--submodule=short", "--ignore-submodules=none",
                 firstParent, head, "--", .. paths], token,
                CommitReviewEnvironment, MaximumCommitPatchBytes);
            return patch.ExitCode == 0 ? DecodePatch(patch.StdOut, token) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static bool IsInCommitReviewScope(string path, string checkout, string directory) =>
        !string.IsNullOrEmpty(path) &&
        !path.Split('/').Any(part => part is "" or "." or ".." || part.Contains('\\') || part.Any(char.IsControl)) &&
        WorkspaceFilePreviewRoute.Resolve(path, checkout, [directory]) is { Kind: WorkspaceFilePreviewKind.File };
}
