using LiberCode.Core.Git;
using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitSyncedDraftTests
{
    [Theory]
    [InlineData("[]", true)]
    [InlineData(" \n[ ]\r\n", true)]
    [InlineData("[] [...] ", false)]
    [InlineData("[{}]", false)]
    [InlineData("{\"items\":[]}", false)]
    [InlineData("", false)]
    [InlineData("[", false)]
    [InlineData("null", false)]
    public void OnlyAnExplicitEmptyBranchResponseCanEstablishAbsence(string answer, bool expected) =>
        Assert.Equal(expected, GitHubSourceControlService.ConfirmedEmptyBranchResponse(answer));

    [Fact]
    public void SyncedRequiresTheCurrentRemoteFeatureTipAndASeparateObservedDefault()
    {
        var head = new string('a', 40);
        var snapshot = new GitShippingBranchSnapshot("feature", head, "origin", "main", "refs/remotes/origin/main",
            new string('b', 40), 1, new("origin/feature", 0, 0), true, "refs/remotes/origin/feature", head);
        Assert.True(snapshot.IsSyncedFeature);
        foreach (var unproven in new[]
        {
            snapshot with { HasUpstream = null }, snapshot with { HasUpstream = false },
            snapshot with { Tracking = null }, snapshot with { Tracking = new("origin/feature", 0, 1) },
            snapshot with { Tracking = new("origin/feature", 1, 0) }, snapshot with { Tracking = new("origin/feature", null, null) },
            snapshot with { Tracking = new("origin/main", 0, 0) }, snapshot with { OwnRemoteTip = null },
            snapshot with { OwnRemoteTip = snapshot.DefaultTip }, snapshot with { DefaultTip = snapshot.Tip },
            snapshot with { UpstreamRef = snapshot.DefaultRef }, snapshot with { DefaultRef = "refs/remotes/other/main" },
            snapshot with { AheadOfDefault = 0 }, snapshot with { Branch = "main" }, snapshot with { Remote = "other" }
        }) Assert.False(unproven.IsSyncedFeature);
    }
}
