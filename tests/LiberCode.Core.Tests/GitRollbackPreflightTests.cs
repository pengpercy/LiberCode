using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitRollbackPreflightTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-rollback-preflight-");
    private readonly GitRollbackPreflight _preflight = new();

    [Fact]
    public async Task ReadyCheckLeavesHeadRefIndexAndWorktreeUntouched()
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var branch = Path.Combine(expected.CommonGitDirectory, "refs", "heads", "fixture");
        var head = Path.Combine(expected.CommonGitDirectory, "HEAD");
        var file = Path.Combine(path, "tracked.txt");
        var before = new[] { index, branch, head, file }.Select(File.ReadAllBytes).ToArray();
        var lastIndexWrite = File.GetLastWriteTimeUtc(index);

        Assert.Equal(GitRollbackPreflightStatus.Ready, await _preflight.InspectAsync(path, expected));
        Assert.Equal(GitRollbackPreflightStatus.AlreadyAtCheckpoint,
            await _preflight.InspectAsync(path, expected with { Checkpoint = expected.Tip }));

        Assert.Equal(lastIndexWrite, File.GetLastWriteTimeUtc(index));
        var after = new[] { index, branch, head, file }.Select(File.ReadAllBytes).ToArray();
        for (var i = 0; i < before.Length; i++) Assert.Equal(before[i], after[i]);
        Assert.Equal(expected.Tip, await Git("rev-parse", "HEAD"));
        Assert.Equal("", await Git("status", "--porcelain=v1"));
    }

    [Fact]
    public async Task InvalidMissingUnrelatedAndMovedTargetsAreRefused()
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var rootCommit = await Git("commit-tree", await Git("rev-parse", "HEAD^{tree}"), "-m", "orphan fixture");
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            await _preflight.InspectAsync(path, expected with { Checkpoint = "HEAD~1" }));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing,
            await _preflight.InspectAsync(path, expected with { Checkpoint = new string('0', expected.Tip.Length) }));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointMissing,
            await _preflight.InspectAsync(path, expected with { Checkpoint = await Git("rev-parse", "HEAD:tracked.txt") }));
        Assert.Equal(GitRollbackPreflightStatus.CheckpointIsNotAncestor,
            await _preflight.InspectAsync(path, expected with { Checkpoint = rootCommit }));
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged,
            await _preflight.InspectAsync(path, expected with { CommonGitDirectory = path }));
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged,
            await _preflight.InspectAsync(path, expected with { BranchReference = "refs/heads/other" }));
        var child = Directory.CreateDirectory(Path.Combine(path, "nested")).FullName;
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged, await _preflight.InspectAsync(child, expected));
        await Git("commit", "--allow-empty", "-m", "tip moved locally");
        Assert.Equal(GitRollbackPreflightStatus.TipChanged, await _preflight.InspectAsync(path, expected));
    }

    [Theory]
    [InlineData("tracked")]
    [InlineData("staged")]
    [InlineData("untracked")]
    public async Task DirtyCheckoutIsRefusedWithoutConsumingChanges(string state)
    {
        var expected = await CreateCheckoutAsync();
        var path = expected.CheckoutRoot;
        var file = Path.Combine(path, state == "untracked" ? "new.txt" : "tracked.txt");
        if (state == "untracked") await Git("config", "status.showUntrackedFiles", "no");
        await File.WriteAllTextAsync(file, "still here");
        if (state == "staged") await Git("add", "--", "tracked.txt");
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var before = await File.ReadAllBytesAsync(index);

        Assert.Equal(GitRollbackPreflightStatus.DirtyCheckout, await _preflight.InspectAsync(path, expected));
        Assert.Equal("still here", await File.ReadAllTextAsync(file));
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.Equal(expected.Tip, await Git("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task RepositoryExternalFilterConfigurationIsRejectedBeforeStatus()
    {
        var expected = await CreateCheckoutAsync();
        await Git("config", "filter.fixture.clean", "unused-fake-helper");
        Assert.Equal(GitRollbackPreflightStatus.ExternalFilterConfigured,
            await _preflight.InspectAsync(expected.CheckoutRoot, expected));
    }

    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task IndexFlagsThatMaskTrackedEditsPreventReady(string option)
    {
        var expected = await CreateCheckoutAsync();
        await Git("update-index", option, "--", "tracked.txt");
        var file = Path.Combine(expected.CheckoutRoot, "tracked.txt");
        await File.WriteAllTextAsync(file, "must not be hidden");
        var index = Path.Combine(expected.CommonGitDirectory, "index");
        var snapshot = await File.ReadAllBytesAsync(index);

        Assert.Equal(GitRollbackPreflightStatus.IndexMasksTrackedChanges,
            await _preflight.InspectAsync(expected.CheckoutRoot, expected));
        Assert.Equal("must not be hidden", await File.ReadAllTextAsync(file));
        Assert.Equal(snapshot, await File.ReadAllBytesAsync(index));
    }

    private async Task<GitRollbackExpectation> CreateCheckoutAsync()
    {
        await Git("init", "-b", "fixture");
        await Git("config", "user.name", "Local fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_fixture.FullName, ".disabled-fixture-hooks"));
        await File.WriteAllTextAsync(Path.Combine(_fixture.FullName, "tracked.txt"), "checkpoint bytes");
        await Git("add", "--", "tracked.txt");
        await Git("commit", "-m", "checkpoint");
        var checkpoint = await Git("rev-parse", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(_fixture.FullName, "tracked.txt"), "new committed head bytes");
        await Git("add", "--", "tracked.txt");
        await Git("commit", "-m", "head");
        return new(await Git("rev-parse", "--show-toplevel"), await Git("rev-parse", "--path-format=absolute", "--git-common-dir"),
            "refs/heads/fixture", await Git("rev-parse", "HEAD"), checkpoint);
    }

    private async Task<string> Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _fixture.FullName };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_fixture.FullName, ".absent-global-config");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
