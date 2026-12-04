using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectActionRouteTests
{
    [Fact]
    public void ExactProjectThreadSshTargetAndCheckoutMustStillMatch()
    {
        var offered = new ProjectActionRoute("project-a", "thread-a", "/same/checkout", "user@host-a");
        Assert.True(offered.Matches(offered with { }));
        Assert.False(offered.Matches(offered with { ProjectId = "project-b" }));
        Assert.False(offered.Matches(offered with { ThreadId = "thread-b" }));
        Assert.False(offered.Matches(offered with { ThreadId = null }));
        Assert.False(offered.Matches(offered with { Host = "user@host-b" }));
        Assert.False(offered.Matches(offered with { Host = null }));
        Assert.False(offered.Matches(offered with { Checkout = "/same/CHECKOUT" }));
    }

    [Fact]
    public void RemovingReplacingOrDuplicatingAnActionInvalidatesSavedButton()
    {
        var original = new ProjectAction("same-id", "Build", "fixed harmless fixture");
        Assert.True(ProjectActionRoute.IsStillConfigured(original, [original with { }]));
        Assert.False(ProjectActionRoute.IsStillConfigured(original, []));
        Assert.False(ProjectActionRoute.IsStillConfigured(original, [original with { Command = "replaced" }]));
        Assert.False(ProjectActionRoute.IsStillConfigured(original, [original, original with { PreviewUrl = "http://localhost:3000" }]));
    }
}
