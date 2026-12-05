using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadWorkspaceTargetTests
{
    private static string Local(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), name));

    [Fact]
    public void KeepsExplicitDefaultButNeverRedirectsAnUnavailableNamedProject()
    {
        var designated = Local("libercode-designated-workspace");
        var absent = ThreadWorkspaceTarget.Resolve("thread", "deleted-project", false, null, null, null, null, designated);
        var unbound = ThreadWorkspaceTarget.Resolve("thread", "existing-project", true, null, "", null, null, designated);
        var absentDefault = ThreadWorkspaceTarget.Resolve("thread", "default-workspace", false, null, "", null, null, designated);
        var reservedDefault = ThreadWorkspaceTarget.Resolve("thread", "default-workspace", true, null, "", null, null, designated);
        var projectless = ThreadWorkspaceTarget.Resolve("thread", "", false, null, null, null, null, designated);

        Assert.Null(absent.Path);
        Assert.Null(unbound.Path);
        Assert.Null(absentDefault.Path);
        Assert.Equal(designated, reservedDefault.Path);
        Assert.Equal(designated, projectless.Path);
        Assert.False(absent.CanContinueAt(absent));
    }

    [Fact]
    public void KeepsExactRemoteLocationAndRejectsChangedScopeAcrossAnAwait()
    {
        var configured = ThreadWorkspaceTarget.Resolve("thread", "project", true, "device-a", "/repo", "/worktree", null, Local("unused"));
        Assert.Equal("/worktree", configured.Path);
        Assert.True(configured.IsWorktree);
        Assert.True(configured.CanContinueAt(configured with { }));
        Assert.False(configured.CanContinueAt(configured with { Host = "device-b" }));
        Assert.False(configured.CanContinueAt(configured with { ProjectId = "other-project" }));
        Assert.False(configured.CanContinueAt(configured with { ProjectRoot = "/moved-root" }));
        Assert.False(configured.CanContinueAt(configured with { ThreadId = "other-thread" }));
        Assert.False(configured.CanContinueAt(configured with { Path = "/another/location" }));
        Assert.Null(ThreadWorkspaceTarget.Resolve("thread", "project", true, "device-a", "relative/path", null, null, Local("unused")).Path);
    }

    [Fact]
    public void OnlyExactManagedCheckoutQualifiesForAutomaticRestoration()
    {
        var configured = ThreadWorkspaceTarget.Resolve("thread", "project", true, "device-a", "/repo", "/worktree", "/worktree", Local("unused"));
        var record = new ManagedProjectWorktree("/root", "/repo", "/worktree", "branch", "base", [], [], Host: "device-a");
        Assert.True(configured.AllowsManagedWorktree(record));
        Assert.False(configured.AllowsManagedWorktree(record with { Host = null }));
        Assert.False(configured.AllowsManagedWorktree(record with { ProjectPath = "/other-worktree" }));
        var delegated = ThreadWorkspaceTarget.Resolve("thread", "project", true, "device-a", "/repo", "/worktree", "/delegated", Local("unused"));
        Assert.Equal("/delegated", delegated.Path);
        Assert.False(delegated.IsWorktree);
        Assert.False(delegated.AllowsManagedWorktree(record));
    }

    [Fact]
    public void DistinguishesUnobservedTargetFromVerifiedMissingAndRecoverableWorktree()
    {
        var target = new ThreadWorkspaceTarget("thread", "project", "device-a", "/worktree", true);
        Assert.Equal(ThreadWorkspacePhase.Unknown, ThreadWorkspaceReadiness.Observe(target, null, managed: false));
        Assert.Equal(ThreadWorkspacePhase.Unknown, ThreadWorkspaceReadiness.Observe(target, true, managed: false));
        Assert.Equal(ThreadWorkspacePhase.WorktreeMissing, ThreadWorkspaceReadiness.Observe(target, false, managed: false));
        Assert.Equal(ThreadWorkspacePhase.WorktreeRecoverable, ThreadWorkspaceReadiness.Observe(target, false, managed: true));
        Assert.Equal(ThreadWorkspacePhase.Unavailable, ThreadWorkspaceReadiness.Observe(target with { IsWorktree = false }, false, managed: true));
        Assert.Equal(ThreadWorkspacePhase.Unavailable, ThreadWorkspaceReadiness.Observe(target with { Path = null }, null, managed: false));
    }
}
