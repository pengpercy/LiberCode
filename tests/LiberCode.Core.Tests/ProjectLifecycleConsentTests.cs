using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectLifecycleConsentTests
{
    [Fact]
    public void RequiresExplicitProjectAndExactCommandTriggerWithoutTrustingInheritedOrImportedFlags()
    {
        var action = new ProjectAction("setup", "Build", "echo safe", RunOnWorktreeCreate: true);
        var options = new ProjectConfiguration { OverridesActions = true, Actions = [action] };
        Assert.False(ProjectLifecycleConsent.IsApproved(options, action, "a", "/checkout/a"));
        Assert.False(ProjectLifecycleConsent.IsApproved(options, action.AsManualImport("import"), "a", "/checkout/a"));
        var stamp = ProjectLifecycleConsent.Fingerprint(action, "a", "/checkout/a");
        options.ActionApprovals.Add(action.Id, stamp);
        options = ProjectConfiguration.Read(options.Serialize());

        Assert.True(ProjectLifecycleConsent.IsApproved(options, action, "a", "/checkout/a"));
        Assert.False(ProjectLifecycleConsent.IsApproved(options, action, "b", "/checkout/a"));
        Assert.False(ProjectLifecycleConsent.IsApproved(options, action, "a", "/checkout/b"));
        Assert.False(ProjectLifecycleConsent.IsApproved(options with { RemoteHost = "ssh-host" }, action, "a", "/checkout/a"));
        Assert.False(ProjectLifecycleConsent.IsApproved(options with { OverridesActions = false }, action, "a", "/checkout/a"));
        foreach (var changed in new[]
        {
            action with { Command = "echo replacement" },
            action with { RunOnSettle = true },
            action with { Async = !action.Async },
            action with { AutoOpenPreview = true, PreviewUrl = "https://example.invalid" }
        })
            Assert.False(ProjectLifecycleConsent.IsApproved(options with { Actions = [changed] }, changed, "a", "/checkout/a"));
    }
}
