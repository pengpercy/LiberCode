using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledCheckoutIdentityTests
{
    private const string Project = "/srv/team/repo";
    private const string Checkout = "/srv/work area/linked";
    private const string Common = Project + "/.git";

    [Fact]
    public async Task AcceptsExactRegisteredSshCheckoutWithPosixPaths()
    {
        var result = await ScheduledCheckoutIdentity.FindAsync(FakeMachine(Checkout, Common, Checkout),
            Project, Checkout, default);
        Assert.NotNull(result);
        Assert.Equal(Checkout, result.Path);
        Assert.Equal("feature/ui", result.Branch);
    }

    [Theory]
    [InlineData(Checkout + "/nested", Common, Checkout)]
    [InlineData(Checkout, "/srv/unrelated/.git", Checkout)]
    [InlineData(Checkout, Common, "/srv/work area/LINKED")]
    public async Task RejectsInexactRootReplacedRepositoryAndWrongCase(string reportedRoot, string common, string registered)
    {
        var result = await ScheduledCheckoutIdentity.FindAsync(FakeMachine(reportedRoot, common, registered),
            Project, Checkout, default);
        Assert.Null(result);
    }

    private static ProjectMachine FakeMachine(string root, string common, string registered) =>
        new("saved-ssh-host", (directory, executable, arguments, _, _, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (executable == "/bin/sh")
            {
                Assert.Equal(Checkout, arguments[^1]);
                return Task.FromResult((0, "d", ""));
            }
            Assert.Equal("git", executable);
            if (arguments.Contains("--show-toplevel")) return Task.FromResult((0, root + "\n", ""));
            if (arguments.Contains("--git-common-dir"))
                return Task.FromResult((0, (directory == Project ? Common : common) + "\n", ""));
            Assert.Equal(Project, directory);
            Assert.Equal(new[] { "worktree", "list", "--porcelain", "-z" }, arguments);
            return Task.FromResult((0, $"worktree {registered}\0HEAD 0123456\0branch refs/heads/feature/ui\0\0", ""));
        });
}
