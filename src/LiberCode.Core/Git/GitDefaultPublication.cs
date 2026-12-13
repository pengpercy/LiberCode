namespace LiberCode.Core.Git;

/// <summary>A local UI observation only. Never authorizes a commit or push.</summary>
public sealed class GitDefaultPublication
{
    internal GitDefaultPublication(GitShippingBranchSnapshot snapshot, bool? hasChanges, string? endpoint)
    {
        Snapshot = snapshot;
        HasChanges = hasChanges;
        Endpoint = endpoint;
    }

    public GitShippingBranchSnapshot Snapshot { get; }
    public bool? HasChanges { get; }
    private string? Endpoint { get; }

    public bool Matches(GitQuickPublicationPlan plan) =>
        HasChanges == true && plan.Staged is not null && plan.Branch == "refs/heads/" + Snapshot.Branch &&
        plan.CurrentCommit == Snapshot.Tip && plan.Remote == Snapshot.Remote &&
        plan.RemoteBranch == plan.Branch && plan.Endpoint == Endpoint;
}

public sealed partial class GitQuickPublication
{
    // Only remote HEAD establishes a default. Do not guess based on "main" or
    // interpret the absence of a hosting response as an empty PR list. For an
    // actual default the action is the same with or without an open PR.
    public static async Task<GitDefaultPublication?> ObserveDefaultPublicationAsync(string checkout,
        GitShippingBranchSnapshot? snapshot, GitTrackingBranchStatus? tracking, CancellationToken token)
    {
        if (snapshot is null || snapshot.Branch != snapshot.DefaultBranch ||
            tracking is not { Ahead: 0, Behind: 0 }) return null;
        var unknown = new GitDefaultPublication(snapshot, null, null);
        if (snapshot.Tracking != tracking || snapshot.HasUpstream != true ||
            tracking.Label != $"{snapshot.Remote}/{snapshot.Branch}" || snapshot.UpstreamRef != snapshot.DefaultRef ||
            snapshot.DefaultRef != "refs/remotes/" + tracking.Label || snapshot.AheadOfDefault != 0 ||
            snapshot.Tip != snapshot.DefaultTip || snapshot.Tip != snapshot.OwnRemoteTip) return unknown;

        var status = await GitAsync(checkout, ["status", "--porcelain=v2", "--branch", "-z", "--no-renames",
            "--untracked-files=normal", "--ignore-submodules=none"], token);
        if (status.ExitCode != 0 || !status.StdOut.EndsWith('\0')) return unknown;
        var records = status.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (!records.Contains("# branch.oid " + snapshot.Tip) || !records.Contains("# branch.head " + snapshot.Branch) ||
            !records.Contains("# branch.upstream " + tracking.Label) || !records.Contains("# branch.ab +0 -0") ||
            records.Any(row => !row.StartsWith("# ", StringComparison.Ordinal) &&
                !row.StartsWith("1 ", StringComparison.Ordinal) && !row.StartsWith("? ", StringComparison.Ordinal))) return unknown;
        if (records.All(row => row.StartsWith("# ", StringComparison.Ordinal))) return new(snapshot, false, null);

        // Pin the displayed action to one destination. The full preparation below
        // the button still checks push overrides and reviews only the staged index.
        var endpoint = await GetLineAsync(checkout, ["remote", "get-url", "--push", "--all", "--", snapshot.Remote], token);
        return endpoint is not null && IsSupportedEndpoint(endpoint) ? new(snapshot, true, endpoint) : unknown;
    }
}
