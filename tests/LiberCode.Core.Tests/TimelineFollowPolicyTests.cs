using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TimelineFollowPolicyTests
{
    [Fact]
    public void ReleasedAtEndDoesNotFollowUntilActuallyLeavingAndReturning()
    {
        var policy = new TimelineFollowPolicy();
        policy.Open("A");
        policy.Navigate(atEnd: true);
        policy.UserOffsetChanged(atEnd: true);
        policy.Navigate(atEnd: true);
        policy.UserOffsetChanged(atEnd: true);
        Assert.Equal(TimelineFollowMode.FreeScrolling, policy.Mode);
        Assert.False(policy.TryAnchor("too early"));
        policy.UserOffsetChanged(atEnd: false);
        policy.UserOffsetChanged(atEnd: true);
        Assert.True(policy.TryAnchor("after return"));

        policy.Navigate(atEnd: true);
        policy.FollowEnd(); // Deliberate "jump to latest" remains immediate.
        Assert.Equal(TimelineFollowMode.FollowingEnd, policy.Mode);
    }

    [Fact]
    public void BrowsingCannotBePulledByANewTurnUntilTheUserReachesEnd()
    {
        var policy = new TimelineFollowPolicy();
        policy.Open("A");
        Assert.True(policy.TryAnchor("first"));
        Assert.Equal(TimelineFollowMode.AnchoringNewTurn, policy.Mode);
        Assert.False(policy.ReleaseAnchor("another", followEnd: true));
        policy.Navigate();
        Assert.False(policy.TryAnchor("second"));
        Assert.False(policy.ReleaseAnchor("first", followEnd: true));
        policy.UserOffsetChanged(atEnd: true);
        Assert.True(policy.TryAnchor("third"));
        Assert.True(policy.ReleaseAnchor("third", followEnd: true));
        Assert.Equal(TimelineFollowMode.FollowingEnd, policy.Mode);
        Assert.Null(policy.AnchorKey);
    }

    [Fact]
    public void VisitChangesFenceCallbacksEvenWhenReturningToTheSameThread()
    {
        var policy = new TimelineFollowPolicy();
        policy.Open("A");
        var originalVisit = policy.Visit;
        var point = new TimelineViewportPosition("stable-run", "saved-turn", -18, 300, AtEnd: false);
        policy.Remember(originalVisit, point);
        policy.Open("B");
        Assert.False(policy.Owns(originalVisit, "A"));
        policy.Remember(originalVisit, point with { ScrollOffset = 999 });
        Assert.Equal(point, policy.Open("A"));
        Assert.False(policy.Owns(originalVisit, "A"));
        Assert.True(policy.Owns(policy.Visit, "A"));
        Assert.Equal(TimelineFollowMode.FreeScrolling, policy.Mode);
    }

    [Fact]
    public void StoredAtEndVisitFollowsLiveAndOldCursorSnapshotsAreBounded()
    {
        var policy = new TimelineFollowPolicy();
        for (var i = 0; i < 101; i++)
        {
            policy.Open($"A{i}");
            policy.Remember(policy.Visit, new("run", "turn", 0, i, AtEnd: true));
        }
        Assert.Null(policy.Open("A0"));
        Assert.Equal(100, policy.Open("A100")?.ScrollOffset);
        Assert.Equal(TimelineFollowMode.FollowingEnd, policy.Mode);
    }
}
