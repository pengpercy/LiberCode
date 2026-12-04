using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class GitLocalPublicationPushTests : IDisposable
{
    private const string RemoteRef = "refs/heads/review";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-local-publish-");

    [Fact]
    public async Task ConfirmedPushUsesImmutableCommitAndOneExactRefWithoutChangingBranchesOrTracking()
    {
        var (checkout, remote, _, baseCommit) = await SeedAsync();
        var proposed = await Commit(checkout, "proposal.txt");
        await Git(checkout, "tag", "-m", "local tag", "local-only");
        await Git(checkout, "config", "push.followTags", "true");
        var before = await LocalState(checkout);
        var indexPath = Path.Combine(checkout, ".git", "index");
        var indexBefore = await File.ReadAllBytesAsync(indexPath);
        var commands = new List<string[]>();
        var adapter = Publication(commands);
        var plan = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));

        Assert.Equal(baseCommit, plan.ObservedRemoteCommit);
        Assert.Equal(proposed, plan.Commit);
        Assert.Equal(GitLocalPushStatus.Verified, await adapter.PushConfirmedAsync(plan));
        Assert.Equal(proposed, await Git(remote, "rev-parse", RemoteRef));
        Assert.Equal(baseCommit, await Git(remote, "rev-parse", "refs/heads/main"));
        Assert.Empty(await Git(remote, "for-each-ref", "refs/tags"));
        var push = Assert.Single(commands);
        Assert.Equal(new[] { "-c", "push.autoSetupRemote=false", "push", "--porcelain", "--no-follow-tags",
            "--recurse-submodules=no", "--", remote, $"{proposed}:{RemoteRef}" }, push);
        Assert.Equal(before, await LocalState(checkout));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(indexPath));
        Assert.Equal(GitLocalPushStatus.ConfirmationUsed, await adapter.PushConfirmedAsync(plan));
        Assert.Single(commands);

        // A fresh plan already at the intended commit is verified read-only.
        var alreadyDone = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        Assert.Equal(GitLocalPushStatus.Verified, await adapter.PushConfirmedAsync(alreadyDone));
        Assert.Single(commands);
    }

    [Fact]
    public async Task ChangedRemoteConsumesOldConfirmationAndFreshConfirmationDoesNotForceDivergence()
    {
        var (checkout, remote, other, _) = await SeedAsync();
        await Commit(checkout, "proposal.txt");
        var before = await LocalState(checkout);
        var commands = new List<string[]>();
        var adapter = Publication(commands);
        var oldPlan = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));

        var otherTip = await AdvanceRemote(other, remote);
        Assert.Equal(GitLocalPushStatus.RemoteChanged, await adapter.PushConfirmedAsync(oldPlan));
        Assert.Equal(GitLocalPushStatus.ConfirmationUsed, await adapter.PushConfirmedAsync(oldPlan));
        Assert.Empty(commands);
        Assert.Equal(otherTip, await Git(remote, "rev-parse", RemoteRef));
        Assert.Equal(before, await LocalState(checkout));

        var rechecked = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        Assert.Equal(otherTip, rechecked.ObservedRemoteCommit);
        Assert.Equal(GitLocalPushStatus.PushRejected, await adapter.PushConfirmedAsync(rechecked));
        Assert.Single(commands);
        Assert.Equal(otherTip, await Git(remote, "rev-parse", RemoteRef));
        Assert.Equal(before, await LocalState(checkout));
        Assert.Equal(GitLocalPushStatus.ConfirmationUsed, await adapter.PushConfirmedAsync(rechecked));
        Assert.Single(commands);

        // Explicit fixture-side integration is not an app retry. A new plan
        // captures both the integrated local revision and the verified remote tip.
        await Git(checkout, "fetch", "--no-tags", "--", remote, RemoteRef);
        await Git(checkout, "merge", "--no-edit", "FETCH_HEAD");
        var mergedState = await LocalState(checkout);
        var merged = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        Assert.Equal(otherTip, merged.ObservedRemoteCommit);
        Assert.Equal(GitLocalPushStatus.Verified, await adapter.PushConfirmedAsync(merged));
        Assert.Equal(2, commands.Count);
        Assert.Equal(merged.Commit, await Git(remote, "rev-parse", RemoteRef));
        Assert.Equal(mergedState, await LocalState(checkout));
    }

    [Fact]
    public async Task CompetingNonFastForwardAfterFinalReadIsNotForcedOrRetried()
    {
        var (checkout, remote, other, _) = await SeedAsync();
        var proposal = await Commit(checkout, "proposal.txt");
        var prior = await LocalState(checkout);
        string? otherTip = null;
        var commands = new List<string[]>();
        var adapter = Publication(commands, async () => { otherTip = await AdvanceRemote(other, remote); });
        var plan = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));

        Assert.Equal(GitLocalPushStatus.RemoteChanged, await adapter.PushConfirmedAsync(plan));
        Assert.NotNull(otherTip);
        Assert.NotEqual(proposal, otherTip);
        Assert.Equal(otherTip, await Git(remote, "rev-parse", RemoteRef));
        Assert.Single(commands);
        Assert.Equal(prior, await LocalState(checkout));
        Assert.Equal(GitLocalPushStatus.ConfirmationUsed, await adapter.PushConfirmedAsync(plan));
        Assert.Single(commands);
    }

    [Fact]
    public async Task CheckoutChangeOrLocalUrlRewriteStopsBeforeAnyPush()
    {
        var (checkout, remote, other, baseCommit) = await SeedAsync();
        var commands = new List<string[]>();
        var adapter = Publication(commands);
        var plan = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        await Commit(checkout, "new-local-change.txt");
        Assert.Equal(GitLocalPushStatus.CheckoutChanged, await adapter.PushConfirmedAsync(plan));
        Assert.Empty(commands);

        var oldConfiguration = Assert.IsType<GitLocalPushPlan>(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        // The rewrite target is also an isolated local fixture, never an external URL.
        await Git(checkout, "config", "--add", $"url.{other}.pushInsteadOf", remote);
        Assert.Equal(GitLocalPushStatus.ReadFailed, await adapter.PushConfirmedAsync(oldConfiguration));
        Assert.Null(await adapter.CaptureAsync(checkout, "work", remote, "review"));
        Assert.Empty(commands);
        Assert.Equal(baseCommit, await Git(remote, "rev-parse", RemoteRef));
        Assert.Null(await adapter.CaptureAsync(checkout, "work", other, "review")); // ordinary clone, not bare
        await Git(checkout, "config", "--unset-all", $"url.{other}.pushInsteadOf");
        await Git(remote, "symbolic-ref", RemoteRef, "refs/heads/main");
        Assert.Null(await adapter.CaptureAsync(checkout, "work", remote, "review"));
    }

    private static GitLocalPublicationPush Publication(List<string[]> pushes, Func<Task>? beforePush = null) =>
        new(new ProjectMachine(command: async (directory, executable, args, input, environment, token) =>
        {
            Assert.Equal("git", executable);
            Assert.Equal("file", environment!["GIT_ALLOW_PROTOCOL"]);
            if (args.Contains("push"))
            {
                var command = args.ToArray();
                Assert.DoesNotContain(command, item => item.StartsWith("--force", StringComparison.Ordinal) || item is "-f" or "-u");
                Assert.All(command, item => Assert.False(item.StartsWith('+')));
                pushes.Add(command);
                if (beforePush is not null) await beforePush();
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, environment);
        }));

    private async Task<(string Checkout, string Remote, string Other, string BaseCommit)> SeedAsync()
    {
        var checkout = _root.CreateSubdirectory("checkout").FullName;
        var remote = _root.CreateSubdirectory("bare fixture with space").FullName;
        var other = Path.Combine(_root.FullName, "competing checkout");
        await Git(checkout, "init", "-b", "main");
        await Configure(checkout);
        var baseCommit = await Commit(checkout, "base.txt");
        await Git(remote, "init", "--bare", "-b", "main");
        await Git(checkout, "push", "--", remote, "HEAD:refs/heads/main", $"HEAD:{RemoteRef}");
        await Git(_root.FullName, "clone", "--no-hardlinks", "--", remote, other);
        await Configure(other);
        await Git(checkout, "switch", "-c", "work");
        return (checkout, remote, other, baseCommit);
    }

    private static async Task<string> AdvanceRemote(string other, string remote)
    {
        var tip = await Commit(other, "competitor.txt");
        await Git(other, "push", "--", remote, $"HEAD:{RemoteRef}");
        return tip;
    }

    private static async Task<string> Commit(string checkout, string path)
    {
        await File.WriteAllTextAsync(Path.Combine(checkout, path), path + "\n");
        await Git(checkout, "add", "--", path);
        await Git(checkout, "commit", "--no-gpg-sign", "-m", path);
        return await Git(checkout, "rev-parse", "HEAD");
    }

    private static async Task Configure(string path)
    {
        await Git(path, "config", "user.name", "Publication fixture");
        await Git(path, "config", "user.email", "fixture@example.invalid");
        await Git(path, "config", "commit.gpgsign", "false");
        await Git(path, "config", "tag.gpgSign", "false");
        await Git(path, "config", "core.hooksPath", Path.Combine(path, ".no-fixture-hooks"));
    }

    private static async Task<string[]> LocalState(string path) =>
        [await Git(path, "for-each-ref", "--format=%(refname) %(objectname)"),
         await Git(path, "symbolic-ref", "HEAD"), await Git(path, "status", "--porcelain"),
         await File.ReadAllTextAsync(Path.Combine(path, ".git", "config"))];

    private static async Task<string> Git(string checkout, params string[] arguments)
    {
        var output = await ProjectMachine.Local.RunAsync(checkout, "git", arguments, CancellationToken.None,
            environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_OPTIONAL_LOCKS"] = "0" });
        Assert.True(output.ExitCode == 0, output.StdErr);
        return output.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _root.Delete(recursive: true);
}
