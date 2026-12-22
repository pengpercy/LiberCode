namespace LiberCode.Core.Git;

/// <summary>A local branch-range comparison pinned to two committed trees, not the index or disk contents.</summary>
public sealed record GitCommittedBranchChanges(string Checkout, string BaseReference, string BaseTip,
    string MergeBase, string Head, IReadOnlyList<GitFileDiffEntry> Files);

public sealed partial class GitWorkspaceService
{
    private sealed record CommittedBranchObservation(string Checkout, string Prefix, string? HeadReference,
        string BaseTip, string Head);

    public async Task<GitCommittedBranchChanges?> ReadCommittedBranchChangesAsync(string directory,
        string exactBaseReference, CancellationToken token = default)
    {
        if (!_machine.SupportsLosslessLocalOutput ||
            !(exactBaseReference.StartsWith("refs/heads/", StringComparison.Ordinal) ||
              exactBaseReference.StartsWith("refs/remotes/", StringComparison.Ordinal)) ||
            exactBaseReference.Any(char.IsControl) ||
            (await RunReadOnlyComparisonAsync(directory, ["check-ref-format", exactBaseReference], token)).ExitCode != 0)
            return null;

        if (await ObserveAsync() is not { } owner) return null;
        var common = await RunReadOnlyComparisonAsync(owner.Checkout, ["merge-base", owner.Head, owner.BaseTip], token);
        var mergeBase = common.StdOut.TrimEnd('\r', '\n');
        if (common.ExitCode != 0 || !IsFullObjectId(mergeBase) || mergeBase.Length != owner.Head.Length) return null;

        // A literal prefix restricts project subfolders at the Git boundary. The parsed
        // paths are also checked before the UI receives them. Both sides stay immutable.
        string[] paths = owner.Prefix.Length == 0 ? [] : [owner.Prefix + "/"];
        var patch = await ReadCommitPatchAsync(owner.Checkout, mergeBase, owner.Head, paths, token);
        if (patch is null) return null;
        var entries = new List<GitFileDiffEntry>();
        ParseMultiFileUnifiedDiff(patch, entries);
        var files = entries
            .Where(entry => IsInCommitReviewScope(entry.RelativePath, owner.Checkout, directory))
            .Select(entry => entry with { Lines = Array.AsReadOnly(entry.Lines.ToArray()) })
            .ToArray();
        if (await ObserveAsync() != owner) return null;
        token.ThrowIfCancellationRequested();
        return new(owner.Checkout, exactBaseReference, owner.BaseTip, mergeBase, owner.Head, Array.AsReadOnly(files));

        async Task<CommittedBranchObservation?> ObserveAsync()
        {
            if (await GetRepositoryRootAsync(directory, token) is not { } checkout ||
                await GetRepositoryPrefixAsync(directory, token) is not { } prefix) return null;
            var symbolic = await RunReadOnlyComparisonAsync(checkout, ["symbolic-ref", "--quiet", "HEAD"], token);
            string? headReference = null;
            if (symbolic.ExitCode == 0)
            {
                headReference = symbolic.StdOut.TrimEnd('\r', '\n');
                if (!headReference.StartsWith("refs/heads/", StringComparison.Ordinal) ||
                    headReference.Any(char.IsControl)) return null;
            }
            else if (symbolic.ExitCode != 1) return null; // A detached HEAD is valid; a failed lookup is not.

            var head = await ReadCommitAsync(checkout, "HEAD");
            // rev-parse can try other ref namespaces even for a full-looking name.
            var exact = await RunReadOnlyComparisonAsync(checkout,
                ["show-ref", "--verify", "--hash", exactBaseReference], token);
            var basis = exact.StdOut.TrimEnd('\r', '\n');
            if (head is null || exact.ExitCode != 0 || !IsFullObjectId(basis) || head.Length != basis.Length)
                return null;
            var objectType = await RunReadOnlyComparisonAsync(checkout, ["cat-file", "-t", basis], token);
            if (objectType.ExitCode != 0 || objectType.StdOut.TrimEnd('\r', '\n') != "commit") return null;
            return new(checkout, prefix, headReference, basis, head);
        }

        async Task<string?> ReadCommitAsync(string checkout, string revision)
        {
            var resolved = await RunReadOnlyComparisonAsync(checkout,
                ["rev-parse", "--verify", "--end-of-options", revision + "^{commit}"], token);
            var sha = resolved.StdOut.TrimEnd('\r', '\n');
            return resolved.ExitCode == 0 && IsFullObjectId(sha) ? sha : null;
        }
    }
}
