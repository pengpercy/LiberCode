namespace LiberCode.Core.Git;

public sealed record GitLocalPullRequestOpenResult(GitBranchSwitchResult Switch, bool? IsOnPullRequestHead)
{
    public bool Opened => IsOnPullRequestHead.HasValue;
}

public sealed partial class GitWorkspaceService
{
    /// <summary>Opens an admitted, existing local PR branch without changing its tip or fetching.</summary>
    public async Task<GitLocalPullRequestOpenResult> OpenObservedLocalPullRequestBranchAsync(
        string directory, string branch, string observedPullRequestHead,
        Func<IReadOnlyList<GitBusyCheckout>> readBusy, Func<bool> stillSelected,
        Func<CancellationToken, Task<bool>> stillAdmitted, CancellationToken token = default)
    {
        if (_machine.IsRemote || !IsFullObjectId(observedPullRequestHead))
            return new(new(false), null);

        var worktrees = new WorktreeManager(_machine);
        if (!await worktrees.IsExactBranchNameAsync(directory, branch, token))
            return new(new(false), null);
        var admission = await worktrees.AdmitMutationAsync(directory, token);
        using var lease = admission.Lease;
        if (!admission.Allowed) return new(new(false, WorkspaceChanged: true), null);

        var branchRef = "refs/heads/" + branch;
        string? checkedTip = null;
        string? checkedCheckout = null;
        var result = await SwitchBranchWhenIdleCoreAsync(directory, branch, null, readBusy, stillSelected, token,
            beforeSwitch: async (checkout, ct) =>
            {
                if (!_machine.SamePath(checkout, directory) || !await stillAdmitted(ct)) return false;
                var local = await RunReadOnlyComparisonAsync(checkout, ["show-ref", "--verify", "--hash", branchRef], ct);
                var tip = local.StdOut.TrimEnd('\r', '\n');
                if (local.ExitCode != 0 || !IsFullObjectId(tip)) return false;
                var basis = await RunReadOnlyComparisonAsync(checkout, ["cat-file", "-t", observedPullRequestHead], ct);
                if (basis.ExitCode != 0 || basis.StdOut.TrimEnd('\r', '\n') != "commit" ||
                    !await IsPastShippingTipAsync(checkout, observedPullRequestHead, tip, ct))
                    return false;
                var last = await RunReadOnlyComparisonAsync(checkout, ["show-ref", "--verify", "--hash", branchRef], ct);
                if (last.ExitCode != 0 || last.StdOut.TrimEnd('\r', '\n') != tip) return false;
                checkedTip = tip;
                checkedCheckout = checkout;
                return true;
            });

        if (result.ExitCode is null || checkedTip is null || checkedCheckout is null ||
            await ReadWorktreeOwnershipAsync(directory, token) is not { } current ||
            !_machine.SamePath(current.Root, checkedCheckout) || current.Reference != branchRef)
            return new(result, null);
        var head = await RunReadOnlyComparisonAsync(directory, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        if (head.ExitCode != 0 || head.StdOut.TrimEnd('\r', '\n') != checkedTip)
            return new(result, null);
        // A post-checkout hook may fail even when Git changed the working branch. Report the verified result.
        return new(result, checkedTip == observedPullRequestHead);
    }
}
