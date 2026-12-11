using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public sealed record GitCommitReview(string Checkout, string Base, string Head, string Patch, IReadOnlyList<GitFileDiffEntry> Files);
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

    public async Task<GitCommitReview?> ReadCommitReviewAsync(string directory, string commit, CancellationToken token)
    {
        var pair = await ReadCommitReviewPairAsync(directory, commit, token);
        if (pair is not { } selection) return null;
        var prefix = await GetRepositoryPrefixAsync(directory, token);
        if (prefix is null) return null;
        string[] paths = prefix.Length == 0 ? Array.Empty<string>() : [prefix];
        var patch = await ReadCommitPatchAsync(selection.Checkout, selection.Base, selection.Head, paths, token);
        if (patch is null) return null;
        var entries = new List<GitFileDiffEntry>();
        ParseMultiFileUnifiedDiff(patch, entries);
        return new(selection.Checkout, selection.Base, selection.Head, patch,
            entries.Where(entry => IsInCommitReviewScope(entry.RelativePath, selection.Checkout, directory)).ToArray());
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
        if (patch is null) return null;
        if (file.IsBinary || file.IsGitLink) return new(patch, null);

        byte[]? old = file.Status == "A" ? [] : await ReadReviewBaseBlobAsync(selection.Checkout, selection.Base, previous, token);
        byte[]? next = file.Status == "D" ? [] : await ReadReviewBaseBlobAsync(selection.Checkout, selection.Head, file.RelativePath, token);
        if (old is null || next is null) return new(patch, null);
        try { return new(patch, new(PreviewTextDecoder.Decode(old).Text, PreviewTextDecoder.Decode(next).Text)); }
        catch (InvalidDataException) { return new(patch, null); }
    }

    private async Task<(string Checkout, string Base, string Head)?> ReadCommitReviewPairAsync(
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
            var rawParent = obj.StdOut[(treeEnd + 1)..parentEnd];
            if (!rawParent.StartsWith("parent ", StringComparison.Ordinal)) return null;
            var parent = rawParent["parent ".Length..];
            return IsFullObjectId(parent) && parent.Length == head.Length ? (checkout, parent, head) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private async Task<string?> ReadCommitPatchAsync(string checkout, string firstParent, string head,
        string[] paths, CancellationToken token)
    {
        try
        {
            var patch = await _machine.RunLosslessLocalOutputAsync(checkout, "git",
                ["--literal-pathspecs", "-c", "core.quotepath=false", "-c", "diff.suppressBlankEmpty=false",
                 "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--find-renames", "--no-relative",
                 "--src-prefix=a/", "--dst-prefix=b/", firstParent, head, "--", .. paths], token,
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
