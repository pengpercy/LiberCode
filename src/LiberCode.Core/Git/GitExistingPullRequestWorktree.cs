namespace LiberCode.Core.Git;

public sealed record GitExistingPullRequestWorktree(string Path, string Branch, string HeadObject, bool IsOnPullRequestHead);

public sealed partial class GitWorkspaceService
{
    public async Task<GitExistingPullRequestWorktree?> InspectExistingPullRequestWorktreeAsync(string source,
        string candidate, string branch, string advertisedHead, CancellationToken token = default)
    {
        if (_machine.IsRemote || !IsFullObjectId(advertisedHead) || !_machine.IsAbsolute(source) ||
            !_machine.IsAbsolute(candidate) || _machine.SamePath(source, candidate) ||
            !await new WorktreeManager(_machine).IsExactBranchNameAsync(source, branch, token))
            return null;

        var sourceOwner = await ReadWorktreeOwnershipAsync(source, token);
        var owner = await ReadWorktreeOwnershipAsync(candidate, token);
        if (sourceOwner is null || owner is null || !_machine.SamePath(sourceOwner.Root, source) ||
            !_machine.SamePath(owner.Root, candidate) || !_machine.SamePath(owner.CommonDirectory, sourceOwner.CommonDirectory) ||
            owner.Reference != "refs/heads/" + branch) return null;

        var listed = await ListCurrentWorktreesAsync(sourceOwner.Root, token);
        if (listed.Count(item => _machine.SamePath(item.Path, owner.Root) && item.Branch == branch) != 1) return null;
        var head = await ReadCheckedOutCommit();
        if (head is null || await ReadWorktreeOwnershipAsync(candidate, token) != owner ||
            await ReadWorktreeOwnershipAsync(source, token) != sourceOwner ||
            head != await ReadCheckedOutCommit()) return null;
        return new(owner.Root, branch, head, string.Equals(head, advertisedHead, StringComparison.OrdinalIgnoreCase));

        async Task<string?> ReadCheckedOutCommit()
        {
            var result = await RunReadOnlyComparisonAsync(candidate, ["rev-parse", "--verify", "HEAD^{commit}"], token);
            var oid = result.StdOut.TrimEnd('\r', '\n');
            return result.ExitCode == 0 && IsFullObjectId(oid) ? oid : null;
        }
    }
}
