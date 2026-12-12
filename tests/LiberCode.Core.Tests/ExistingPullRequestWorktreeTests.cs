using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ExistingPullRequestWorktreeTests
{
    [Fact]
    public async Task ExistingLinkedBranchReportsDivergenceButUnrelatedCheckoutCannotBeOpened()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/git")) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-worktree-core-");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var env = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "",
            ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_OPTIONAL_LOCKS"] = "0" };
        try
        {
            const string branch = "feature/pr-dirty";
            var primary = fixture.CreateSubdirectory("primary").FullName;
            var linked = Path.Combine(fixture.FullName, "associated");
            var unrelated = fixture.CreateSubdirectory("foreign").FullName;
            await Setup(primary);
            await Setup(unrelated);
            await Git(primary, "branch", branch);
            await Git(primary, "worktree", "add", "--", linked, branch);
            await Git(unrelated, "switch", "-qc", branch);
            var stale = await Git(linked, "rev-parse", "HEAD");
            File.WriteAllText(Path.Combine(linked, "work.txt"), "unsaved content");
            await Git(primary, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "new observation");
            var advertised = await Git(primary, "rev-parse", "HEAD");
            var service = new GitWorkspaceService();
            var observation = await service.InspectExistingPullRequestWorktreeAsync(primary, linked, branch, advertised, budget.Token);
            Assert.NotNull(observation);
            Assert.False(observation.IsOnPullRequestHead);
            Assert.Equal(stale, observation.HeadObject);
            Assert.Equal(stale, await Git(linked, "rev-parse", "HEAD"));
            Assert.Equal("unsaved content", File.ReadAllText(Path.Combine(linked, "work.txt")));
            Assert.Null(await service.InspectExistingPullRequestWorktreeAsync(primary, unrelated, branch, advertised, budget.Token));
        }
        finally { fixture.Delete(recursive: true); }

        async Task Setup(string cwd)
        {
            await Git(cwd, "init", "-qb", "main");
            File.WriteAllText(Path.Combine(cwd, "work.txt"), "tracked content");
            await Git(cwd, "add", "--", "work.txt");
            await Git(cwd, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", "fixture");
        }

        async Task<string> Git(string cwd, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(cwd, "/usr/bin/git", args, budget.Token, environment: env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
