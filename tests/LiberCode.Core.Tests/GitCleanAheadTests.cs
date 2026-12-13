using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitCleanAheadTests
{
    [Fact]
    public async Task PushShortcutRequiresCleanMatchingBranchAndCurrentTrackingCounts()
    {
        var root = Directory.CreateTempSubdirectory("libercode-clean-ahead-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        const string branch = "feature/review";
        var workspace = new GitWorkspaceService();
        try
        {
            await Git("init", "-qb", "main");
            await Commit("base");
            await Git("remote", "add", "origin", Path.Combine(root.FullName, "offline"));
            await Git("update-ref", "refs/remotes/origin/main", "HEAD");
            await Git("update-ref", "refs/remotes/origin/" + branch, "HEAD");
            await Git("switch", "-c", branch, "--track", "origin/main");
            await Commit("local");
            var inherited = await workspace.GetTrackingBranchStatusAsync(root.FullName, branch, token);
            Assert.False(await Clean(inherited));
            await Git("branch", "--set-upstream-to=origin/" + branch);
            var current = await workspace.GetTrackingBranchStatusAsync(root.FullName, branch, token);
            Assert.NotNull(current);
            Assert.True(await Clean(current));
            Assert.False(await Clean(current with { Ahead = 0 }));
            Assert.False(await Clean(current with { Behind = 1 }));
            Assert.False(await Clean(current with { Label = "other/" + branch }));
            await Commit("new local tip");
            Assert.False(await Clean(current));
            var latest = await workspace.GetTrackingBranchStatusAsync(root.FullName, branch, token);
            Assert.True(await Clean(latest));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "local.txt"), "untracked", token);
            Assert.False(await Clean(latest));
            Assert.False(File.Exists(Path.Combine(root.FullName, ".git", "FETCH_HEAD")));
        }
        finally { root.Delete(recursive: true); }

        Task<bool> Clean(GitTrackingBranchStatus? status) =>
            workspace.IsCleanAheadForPushAsync(root.FullName, branch, status, token);
        Task Commit(string message) => Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + Path.Combine(root.FullName, ".git", "disabled"),
            "commit", "--allow-empty", "-qm", message);
        async Task Git(params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(root.FullName, "git", args, token, environment:
                new Dictionary<string, string>
                {
                    ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
                });
            Assert.True(result.ExitCode == 0, result.StdErr);
        }
    }
}
