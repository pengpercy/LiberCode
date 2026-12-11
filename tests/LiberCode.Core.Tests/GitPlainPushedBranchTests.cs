using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPlainPushedBranchTests
{
    [Fact]
    public async Task FeaturePublishedWithoutChangingDefaultTrackingQualifiesOnlyForItsExactOwnRemoteTip()
    {
        var owner = Directory.CreateTempSubdirectory("libercode-plain-push-status-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        var env = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null", ["GIT_OPTIONAL_LOCKS"] = "0"
        };
        const string feature = "feature/pushed-plain", defaultRef = "refs/remotes/origin/main";
        const string ownRef = "refs/remotes/origin/" + feature;
        try
        {
            await Git("init", "-qb", "main");
            await Commit("base");
            var basis = await Git("rev-parse", "HEAD");
            await Git("remote", "add", "origin", "https://github.com/fixture/repo.git");
            await Git("update-ref", defaultRef, basis);
            await Git("symbolic-ref", "refs/remotes/origin/HEAD", defaultRef);
            await Git("switch", "-c", feature, "--track", "origin/main");
            await Commit("feature");
            var tip = await Git("rev-parse", "HEAD");
            var git = new GitWorkspaceService();

            var unpublished = await git.ObserveShippingBranchAsync(owner.FullName, feature, token);
            Assert.NotNull(unpublished);
            Assert.Equal(defaultRef, unpublished.UpstreamRef);
            Assert.Null(unpublished.OwnRemoteTip);
            Assert.False(unpublished.CanLookUpBranchPullRequest);

            // Seed exactly the local tracking ref that a plain push would
            // leave. No network activity or upstream reassignment occurs.
            await Git("update-ref", ownRef, tip);
            var principal = await git.ObserveShippingBranchAsync(owner.FullName, feature, token);
            Assert.NotNull(principal);
            Assert.Equal(defaultRef, principal.UpstreamRef);
            Assert.Equal(tip, principal.OwnRemoteTip);
            Assert.Equal(1, principal.AheadOfDefault);
            Assert.Equal(unpublished.Tracking, principal.Tracking);
            Assert.True(principal.CanLookUpBranchPullRequest);
            Assert.NotEqual(unpublished, principal);

            await Git("update-ref", ownRef, basis);
            var moved = await git.ObserveShippingBranchAsync(owner.FullName, feature, token);
            Assert.NotNull(moved);
            Assert.Equal(basis, moved.OwnRemoteTip);
            Assert.False(moved.CanLookUpBranchPullRequest);
            await Git("update-ref", "-d", ownRef);
            await Git("update-ref", ownRef + "-not-the-same-branch", tip);
            var similar = await git.ObserveShippingBranchAsync(owner.FullName, feature, token);
            Assert.NotNull(similar);
            Assert.Null(similar.OwnRemoteTip);
            Assert.False(similar.CanLookUpBranchPullRequest);
            Assert.False(File.Exists(Path.Combine(owner.FullName, ".git", "FETCH_HEAD")));
        }
        finally { owner.Delete(recursive: true); }

        async Task Commit(string subject) =>
            _ = await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", subject);

        async Task<string> Git(params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(owner.FullName, "git", args, token, environment: env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
