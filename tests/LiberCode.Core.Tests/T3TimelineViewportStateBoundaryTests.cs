using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TimelineViewportStateBoundaryTests
{
    [Fact]
    public void ClearingTheNativeListVisitDropsOpeningStateAndRejectsStaleCallbacks()
    {
        var policy = new TimelineFollowPolicy();
        policy.Open("a");
        var originalVisit = policy.Visit;
        var saved = new TimelineViewportPosition("row", "turn", -12, 300, AtEnd: false);
        policy.Remember(originalVisit, saved);
        Assert.True(policy.TryAnchor("in-flight"));
        policy.Clear();

        Assert.Null(policy.ThreadId);
        Assert.Null(policy.AnchorKey);
        Assert.Equal(TimelineFollowMode.FollowingEnd, policy.Mode);
        Assert.Null(policy.Open("a"));
        Assert.False(policy.Owns(originalVisit, "a"));
        Assert.False(policy.ReleaseAnchor("in-flight", followEnd: false));
        policy.Remember(originalVisit, saved);
        Assert.Null(policy.Open("a"));
        Assert.True(policy.Owns(policy.Visit, "a"));
    }

    [Fact]
    public void RepeatedNativeNavigationDoesNotRearmUntilAnExplicitUserEndObservation()
    {
        var policy = new TimelineFollowPolicy();
        policy.Open("fixture");
        var visit = policy.Visit;
        policy.Navigate();
        policy.Navigate();

        Assert.Equal(TimelineFollowMode.FreeScrolling, policy.Mode);
        Assert.False(policy.TryAnchor("new"));
        Assert.Equal(visit, policy.Visit);
        policy.UserOffsetChanged(atEnd: false);
        Assert.Equal(TimelineFollowMode.FreeScrolling, policy.Mode);
        policy.UserOffsetChanged(atEnd: true);
        Assert.Equal(TimelineFollowMode.FollowingEnd, policy.Mode);
        Assert.True(policy.TryAnchor("new"));
    }
}
