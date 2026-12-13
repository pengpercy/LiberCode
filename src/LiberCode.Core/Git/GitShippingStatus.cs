using System.Globalization;

namespace LiberCode.Core.Git;

public sealed record GitShippingBranchSnapshot(string Branch, string Tip, string Remote, string DefaultBranch,
    string DefaultRef, string DefaultTip, int AheadOfDefault, GitTrackingBranchStatus? Tracking, bool? HasUpstream,
    string? UpstreamRef = null, string? OwnRemoteTip = null)
{
    internal bool IsSyncedFeature => Branch != DefaultBranch && AheadOfDefault > 0 &&
        HasUpstream == true && Tracking is { Ahead: 0, Behind: 0 } && Tracking.Label == $"{Remote}/{Branch}" &&
        UpstreamRef == $"refs/remotes/{Remote}/{Branch}" && Tip == OwnRemoteTip &&
        DefaultRef == $"refs/remotes/{Remote}/{DefaultBranch}" && DefaultTip != Tip;

    public bool CanLookUpBranchPullRequest => Branch == DefaultBranch ||
        string.Equals(UpstreamRef, $"refs/remotes/{Remote}/{Branch}", StringComparison.Ordinal) ||
        // A plain push can publish the feature's exact tip without changing
        // the inherited default upstream. That is not a PR on the default.
        UpstreamRef == DefaultRef && string.Equals(OwnRemoteTip, Tip, StringComparison.OrdinalIgnoreCase);
}

public sealed partial class GitWorkspaceService
{
    // The review diff can omit untracked files and nested worktree changes. Only a
    // clean status from the same branch and tracking observation may skip commit review.
    public async Task<bool> IsCleanAheadForPushAsync(string directory, string branch,
        GitTrackingBranchStatus? tracking, CancellationToken token)
    {
        if (tracking is not { Ahead: > 0, Behind: 0 }) return false;
        // A feature can retain origin/main as its upstream even after opening a PR.
        // Do not promote a push to that inherited destination as a PR update.
        var slash = tracking.Label.IndexOf('/');
        if (slash < 1 || tracking.Label[(slash + 1)..] != branch) return false;
        return await IsCleanTrackingStatusAsync(directory, branch, tracking, token);
    }

    // null: no confirmed, configured draft target. false: the menu can still
    // preview committed history, but local edits must keep their normal primary action.
    public async Task<bool?> ObserveSyncedDraftAsync(string directory, GitShippingBranchSnapshot snapshot,
        CancellationToken token)
    {
        if (_machine.IsRemote || !snapshot.IsSyncedFeature) return null;
        var config = await RunReadOnlyComparisonAsync(directory, ["config", "--local", "--no-includes", "--null",
            "--get-all", $"branch.{snapshot.Branch}.t3-merge-base-ref"], token);
        if (config.ExitCode != 0 || config.StdOut != snapshot.DefaultRef + "\0" ||
            (await RunReadOnlyComparisonAsync(directory, ["merge-base", "--is-ancestor", snapshot.DefaultTip, snapshot.Tip],
                token)).ExitCode != 0) return null;
        return await IsCleanTrackingStatusAsync(directory, snapshot.Branch, snapshot.Tracking!, token);
    }

    private async Task<bool> IsCleanTrackingStatusAsync(string directory, string branch,
        GitTrackingBranchStatus tracking, CancellationToken token)
    {
        var status = await RunReadOnlyComparisonAsync(directory,
            ["-c", "core.fsmonitor=false", "status", "--porcelain=v2", "--branch", "-z",
                "--untracked-files=normal", "--ignore-submodules=none"], token);
        if (status.ExitCode != 0) return false;
        var records = status.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return records.All(record => record.StartsWith("# ", StringComparison.Ordinal)) &&
            records.Contains("# branch.head " + branch) &&
            records.Contains("# branch.upstream " + tracking.Label) &&
            records.Contains(FormattableString.Invariant($"# branch.ab +{tracking.Ahead} -0"));
    }

    // Uses remote-tracking refs already on disk; never fetches or writes Git state.
    public async Task<GitShippingBranchSnapshot?> ObserveShippingBranchAsync(string directory, string branch,
        CancellationToken token)
    {
        var refs = await ReadComparisonRefsAsync(directory, token);
        if (refs.PrimaryRemote is not { } remote || refs.DefaultRemote is not { } defaultRef ||
            !defaultRef.StartsWith($"refs/remotes/{remote}/", StringComparison.Ordinal) ||
            !refs.Choices.Any(choice => choice.FullName == defaultRef) ||
            !string.Equals(await GetCurrentBranchAsync(directory, token), branch, StringComparison.Ordinal))
            return null;
        var defaultBranch = defaultRef[$"refs/remotes/{remote}/".Length..];
        var head = await RunReadOnlyComparisonAsync(directory, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        var basis = await RunReadOnlyComparisonAsync(directory,
            ["rev-parse", "--verify", "--end-of-options", defaultRef + "^{commit}"], token);
        var tip = head.StdOut.Trim();
        var baseTip = basis.StdOut.Trim();
        if (head.ExitCode != 0 || basis.ExitCode != 0 || !IsFullObjectId(tip) || !IsFullObjectId(baseTip)) return null;
        var count = await RunReadOnlyComparisonAsync(directory,
            ["rev-list", "--count", "--end-of-options", baseTip + ".." + tip, "--"], token);
        if (count.ExitCode != 0 ||
            !int.TryParse(count.StdOut.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ahead)) return null;
        var tracking = await GetTrackingBranchStatusAsync(directory, branch, token);
        var localRef = "refs/heads/" + branch;
        var ownRemoteRef = $"refs/remotes/{remote}/{branch}";
        var trackingState = await RunReadOnlyComparisonAsync(directory, ["for-each-ref",
            "--format=%(refname)%09%(upstream)%09%(upstream:track,nobracket)%09%(objectname)%09%(symref)",
            localRef, ownRemoteRef], token);
        bool? hasUpstream = null;
        string? upstreamRef = null, ownRemoteTip = null;
        if (trackingState.ExitCode == 0)
        {
            foreach (var line in trackingState.StdOut.Split('\n'))
            {
                var fields = line.TrimEnd('\r').Split('\t');
                if (fields is not [var reference, var upstream, var state, var objectId, var symbolic])
                    continue;
                if (reference == ownRemoteRef && symbolic.Length == 0 && IsFullObjectId(objectId) && objectId.Length == tip.Length)
                    ownRemoteTip = objectId;
                else if (reference == localRef)
                {
                    if (upstream.Length > 0) upstreamRef = upstream;
                    if (upstream.Length == 0 || state == "gone") hasUpstream = false;
                    else if (tracking is { Ahead: not null, Behind: not null }) hasUpstream = true;
                }
            }
        }
        return new(branch, tip, remote, defaultBranch, defaultRef, baseTip, ahead, tracking, hasUpstream, upstreamRef, ownRemoteTip);
    }

    public async Task<bool> IsPastShippingTipAsync(string directory, string merged, string observedTip,
        CancellationToken token) =>
        IsFullObjectId(merged) && IsFullObjectId(observedTip) &&
        (await RunReadOnlyComparisonAsync(directory,
            ["merge-base", "--is-ancestor", merged, observedTip, "--"], token)).ExitCode == 0;
}
