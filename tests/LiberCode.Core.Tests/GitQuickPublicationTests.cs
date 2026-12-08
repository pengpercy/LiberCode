using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitQuickPublicationTests : IDisposable
{
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("libercode-publication-entry-");
    private readonly GitQuickPublication _publication = new();
    private string _checkout = "";
    private string _remote = "";
    private string _before = "";

    [Fact]
    public async Task ConfirmCommitsOnlyStagedBytesAndPushesOnlyTheNamedUpstream()
    {
        await InitializeAsync();
        await StageAsync();
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "not staged addition");
        await File.WriteAllTextAsync(Path.Combine(_checkout, "private.txt"), "never publish this");
        await Git(_checkout, "config", "push.default", "matching");
        await Git(_checkout, "config", "remote.target.push", "refs/heads/current:refs/heads/wrong");
        var index = File.ReadAllBytes(Path.Combine(_checkout, ".git", "index"));

        var plan = await ReviewAsync();
        Assert.Equal(_remote, plan.Endpoint);
        Assert.Equal("target", plan.Remote);
        Assert.Equal("refs/heads/review", plan.RemoteBranch);
        Assert.Equal("tracked.txt", Assert.Single(plan.Staged!.StagedFiles).RelativePath);
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(_checkout, ".git", "index")));
        Assert.Empty(await Git(_remote, "for-each-ref", "refs/heads/wrong"));

        Assert.Equal(GitQuickPublicationStatus.Pushed, await _publication.ExecuteConfirmedAsync(plan, () => true));
        var commit = await Git(_checkout, "rev-parse", "HEAD");
        Assert.Equal(commit, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.Equal("staged payload", await Git(_remote, "show", $"{commit}:tracked.txt"));
        Assert.Equal("tracked.txt", await Git(_remote, "diff-tree", "--no-commit-id", "--name-only", "-r", commit));
        Assert.Equal("not staged addition", await File.ReadAllTextAsync(Path.Combine(_checkout, "tracked.txt")));
        Assert.Equal("never publish this", await File.ReadAllTextAsync(Path.Combine(_checkout, "private.txt")));
        Assert.Empty(await Git(_remote, "for-each-ref", "refs/heads/wrong"));
        Assert.False(File.Exists(Path.Combine(_checkout, ".git", "index.lock")));
        Assert.Equal(GitQuickPublicationStatus.Stale, await _publication.ExecuteConfirmedAsync(plan, () => true));
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("destination")]
    [InlineData("endpoint")]
    [InlineData("branch")]
    [InlineData("view")]
    public async Task RefusesConfirmationWhoseIdentityHasChanged(string change)
    {
        await InitializeAsync();
        await StageAsync();
        var plan = await ReviewAsync();
        switch (change)
        {
            case "staging":
                await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "changed staging");
                await Git(_checkout, "add", "--", "tracked.txt");
                break;
            case "destination":
                await Git(_checkout, "config", "branch.current.merge", "refs/heads/other");
                break;
            case "endpoint":
                await Git(_checkout, "remote", "set-url", "--push", "target", Path.Combine(_sandbox.FullName, "does-not-exist"));
                break;
            case "branch":
                await Git(_checkout, "checkout", "-b", "other");
                break;
        }
        var status = await _publication.ExecuteConfirmedAsync(plan, () => change != "view");
        Assert.Equal(change == "view" ? GitQuickPublicationStatus.WorkspaceChanged : GitQuickPublicationStatus.Stale, status);
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.False(File.Exists(Path.Combine(_checkout, ".git", "index.lock")));
    }

    [Fact]
    public async Task PushOnlyDoesNotCommitOrAutoStageAndRejectsAmbiguousRemotes()
    {
        await InitializeAsync();
        await StageAsync();
        var read = await _publication.PrepareAsync(_checkout, includeCommit: false);
        var plan = Assert.IsType<GitQuickPublicationPlan>(read.Plan);
        Assert.Null(plan.Staged);
        Assert.Equal(GitQuickPublicationStatus.Pushed, await _publication.ExecuteConfirmedAsync(plan, () => true));
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal("staged payload", await Git(_checkout, "show", ":tracked.txt"));
        await Git(_checkout, "config", "branch.current.pushRemote", "different");
        Assert.Equal(GitQuickPublicationStatus.TargetUnavailable,
            (await _publication.PrepareAsync(_checkout, includeCommit: false)).Status);
        await Git(_checkout, "config", "--unset", "branch.current.pushRemote");
        var second = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "second.git")).FullName;
        await Git(second, "init", "--bare");
        await Git(_checkout, "config", "--add", "remote.target.pushurl", _remote);
        await Git(_checkout, "config", "--add", "remote.target.pushurl", second);
        Assert.Equal(GitQuickPublicationStatus.TargetUnavailable,
            (await _publication.PrepareAsync(_checkout, includeCommit: false)).Status);
    }

    [Theory]
    [InlineData("pre-commit", "exit 1", GitQuickPublicationStatus.CommitFailed)]
    [InlineData("post-commit", "git config branch.current.merge refs/heads/changed", GitQuickPublicationStatus.CommittedWithoutPush)]
    [InlineData("pre-push", "exit 1", GitQuickPublicationStatus.CommittedPushUnconfirmed)]
    [InlineData("commit-msg", "printf 'changed message\n' > \"$1\"", GitQuickPublicationStatus.CommittedWithoutPush)]
    public async Task HooksKeepTheirBehaviorAndNoFailedStepIsReportedAsPushed(string hook, string command,
        GitQuickPublicationStatus expected)
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await StageAsync();
        await ExecutableFixture.WriteAsync(Path.Combine(_checkout, ".git", "hooks", hook),
            $"#!/bin/sh\n{command}\n");
        var plan = await ReviewAsync();
        Assert.Equal(expected, await _publication.ExecuteConfirmedAsync(plan, () => true));
        Assert.Equal(expected == GitQuickPublicationStatus.CommitFailed, _before == await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
    }

    private async Task<GitQuickPublicationPlan> ReviewAsync() =>
        Assert.IsType<GitQuickPublicationPlan>((await _publication.PrepareAsync(_checkout, includeCommit: true)).Plan);

    private async Task StageAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "staged payload");
        await Git(_checkout, "add", "--", "tracked.txt");
    }

    private async Task InitializeAsync()
    {
        _checkout = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "checkout")).FullName;
        _remote = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "target.git")).FullName;
        await Git(_checkout, "init", "-b", "current");
        await Git(_remote, "init", "--bare");
        _checkout = await Git(_checkout, "rev-parse", "--show-toplevel");
        _remote = await Git(_remote, "rev-parse", "--absolute-git-dir");
        await Git(_checkout, "config", "user.name", "Fixture");
        await Git(_checkout, "config", "user.email", "fixture@example.invalid");
        await Git(_checkout, "config", "commit.gpgsign", "false");
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "initial");
        await Git(_checkout, "add", "--", "tracked.txt");
        await Git(_checkout, "commit", "-m", "fixture");
        await Git(_checkout, "remote", "add", "target", _remote);
        await Git(_checkout, "push", "-u", "target", "HEAD:refs/heads/review");
        _before = await Git(_checkout, "rev-parse", "HEAD");
    }

    private static async Task<string> Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _sandbox.Delete(recursive: true);
}
