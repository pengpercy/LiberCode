using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDefaultBranchComparisonTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-default-branch-");

    [Theory]
    [InlineData("main", false)]
    [InlineData("trunk", true)]
    public async Task NewUntrackedBranchCountsOwnCommitsAgainstRealDefaultWithoutFetching(string defaultBranch, bool hasRemoteHead)
    {
        await SetupAsync(defaultBranch, hasRemoteHead);
        await GitAsync("branch", $"--set-upstream-to=origin/{defaultBranch}", defaultBranch);
        await GitAsync("switch", "-c", "feature/no-upstream");
        await GitAsync("commit", "--allow-empty", "-qm", "feature");
        if (hasRemoteHead) await GitAsync("branch", "-D", defaultBranch);
        var refs = await GitAsync("show-ref", "--head");
        var index = Path.Combine(_root.FullName, ".git", "index");
        var before = await File.ReadAllBytesAsync(index);
        var service = new GitWorkspaceService();
        var delta = await service.GetNoUpstreamDefaultDeltaAsync(_root.FullName, "feature/no-upstream");
        Assert.Equal($"origin/{defaultBranch}", delta?.BaseLabel);
        Assert.False(delta!.HasUpstream);
        Assert.Equal(1, delta.AheadCount);
        Assert.Equal(0, delta.BehindCount);
        Assert.Equal(1, delta.AheadOfDefaultCount);
        Assert.Equal(refs, await GitAsync("show-ref", "--head"));
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.False(File.Exists(Path.Combine(_root.FullName, ".git", "FETCH_HEAD")));
    }

    [Fact]
    public async Task DefaultRefRemainsMarkedWhenOnlyItsRemoteTrackingCopyExists()
    {
        await SetupAsync();
        await GitAsync("branch", "--set-upstream-to=origin/trunk", "trunk");
        var service = new GitWorkspaceService();
        var local = await service.ListDiffBaseReferencesAsync(_root.FullName);
        Assert.Equal("trunk", await service.GetCurrentBranchAsync(_root.FullName));
        Assert.Equal("origin/trunk", await service.GetTrackingBranchAsync(_root.FullName, "trunk"));
        Assert.True(Assert.Single(local, choice => choice.FullName == "refs/heads/trunk").IsDefault);
        Assert.True(Assert.Single(local, choice => choice.FullName == "refs/remotes/origin/trunk").IsDefault);
        await GitAsync("switch", "-c", "feature/only-local");
        await GitAsync("branch", "-D", "trunk");
        var remaining = await service.ListDiffBaseReferencesAsync(_root.FullName);
        Assert.DoesNotContain(remaining, choice => choice.FullName == "refs/heads/trunk");
        Assert.DoesNotContain(remaining, choice => choice.FullName == "refs/remotes/origin/HEAD");
        Assert.True(Assert.Single(remaining, choice => choice.FullName == "refs/remotes/origin/trunk").IsDefault);
        await GitAsync("update-ref", "-d", "refs/remotes/origin/trunk");
        Assert.DoesNotContain(await service.ListDiffBaseReferencesAsync(_root.FullName), choice => choice.IsDefault);
    }

    [Fact]
    public async Task OnlyAnExplicitlyConfiguredChangesBaseEnumeratesBranchRefs()
    {
        await SetupAsync();
        await GitAsync("switch", "-c", "workspace-topic");
        var calls = new List<string>();
        var service = new GitWorkspaceService(new ProjectMachine(command: async (directory, executable, arguments, input, env, token) =>
        {
            calls.Add(arguments[0]);
            return await ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, env);
        }));

        Assert.Null(await service.GetConfiguredChangesBaseAsync(_root.FullName));
        Assert.DoesNotContain("for-each-ref", calls);

        await GitAsync("config", "--local", "branch.workspace-topic.t3-merge-base-ref", "refs/remotes/origin/trunk");
        calls.Clear();
        var configured = await service.GetConfiguredChangesBaseAsync(_root.FullName);
        Assert.Equal("refs/remotes/origin/trunk", configured?.FullName);
        Assert.Single(calls, command => command == "for-each-ref");

        await GitAsync("config", "--local", "branch.workspace-topic.t3-merge-base-ref", "refs/heads/missing-base");
        await GitAsync("config", "--local", "branch.workspace-topic.t3-merge-base", "origin/trunk");
        Assert.Equal("refs/remotes/origin/trunk", (await service.GetConfiguredChangesBaseAsync(_root.FullName))?.FullName);
        Assert.False(File.Exists(Path.Combine(_root.FullName, ".git", "FETCH_HEAD")));
    }

    [Fact]
    public async Task RecordedBranchTotalsUsePinnedCommitsAndRefuseRetargetedOrMovedObservations()
    {
        const string branch = "feature/recorded";
        await SetupAsync("main");
        await GitAsync("remote", "add", "upstream", Path.Combine(_root.FullName, ".other-remote"));
        await GitAsync("update-ref", "refs/remotes/upstream/main", "HEAD");
        await GitAsync("branch", "--set-upstream-to=upstream/main", "main");
        await GitAsync("switch", "--no-track", "-c", branch);
        await GitAsync("config", $"branch.{branch}.t3-merge-base", "main");
        var file = Path.Combine(_root.FullName, "fixture.txt");
        await File.WriteAllTextAsync(file, "changed line\nextra line\n");
        await GitAsync("commit", "-qam", "branch update");
        await File.WriteAllTextAsync(file, "dirty\n");
        var service = new GitWorkspaceService();
        var delta = Assert.IsType<GitDefaultBranchDelta>(await service.GetNoUpstreamDefaultDeltaAsync(_root.FullName, branch));
        Assert.Equal(1, delta.AheadCount);
        Assert.Equal(new GitRecordedBranchTotals("upstream/main", 2, 1),
            await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        // Both tracking refs have the same tip: object IDs and ahead count alone are not a sufficient owner.
        await GitAsync("branch", "--set-upstream-to=origin/main", "main");
        Assert.Null(await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        await GitAsync("branch", "--set-upstream-to=upstream/main", "main");
        await GitAsync("config", $"branch.{branch}.t3-merge-base-ref", "refs/remotes/origin/main");
        Assert.Null(await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        await GitAsync("config", "--unset", $"branch.{branch}.t3-merge-base-ref");
        await GitAsync("commit", "--allow-empty", "-qm", "moved tip");
        Assert.Null(await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        Assert.Equal("dirty\n", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task FinalRecordedObservationRejectsSwitchEvenWhenAllRefTipsRemainIdentical()
    {
        const string branch = "feature/recorded";
        await SetupAsync("main");
        await GitAsync("branch", "--set-upstream-to=origin/main", "main");
        await GitAsync("switch", "--no-track", "-c", branch);
        await GitAsync("config", $"branch.{branch}.t3-merge-base", "main");
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "fixture.txt"), "changed\n");
        await GitAsync("commit", "-qam", "branch update");
        await GitAsync("branch", "--no-track", "sibling");
        var refs = await GitAsync("show-ref", "--head");
        var service = new GitWorkspaceService();
        var delta = Assert.IsType<GitDefaultBranchDelta>(await service.GetNoUpstreamDefaultDeltaAsync(_root.FullName, branch));
        Assert.Equal(new GitRecordedBranchTotals("origin/main", 1, 1),
            await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));

        var reads = 0;
        var switchAtLastRead = false;
        var switching = new GitWorkspaceService(new ProjectMachine(command: async (directory, executable, args, input, env, token) =>
        {
            if (args[0] == "for-each-ref" && ++reads == 2 && switchAtLastRead) await GitAsync("switch", "-q", "sibling");
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, env);
        }));
        Assert.Equal(new GitRecordedBranchTotals("origin/main", 1, 1),
            await switching.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        Assert.Equal(2, reads);
        reads = 0;
        switchAtLastRead = true;
        Assert.Null(await switching.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        Assert.Equal(2, reads);
        Assert.Equal("sibling", await GitAsync("branch", "--show-current"));
        Assert.Equal(refs, await GitAsync("show-ref", "--head"));
    }

    [Fact]
    public async Task RecordedBranchTotalsOmitUnknownOrExcessiveRangesInsteadOfShowingZero()
    {
        const string branch = "feature/large";
        await SetupAsync("main");
        await GitAsync("branch", "--set-upstream-to=origin/main", "main");
        await GitAsync("switch", "--no-track", "-c", branch);
        await GitAsync("config", $"branch.{branch}.t3-merge-base", "main");
        var service = new GitWorkspaceService();
        var file = Path.Combine(_root.FullName, "fixture.txt");
        await File.WriteAllBytesAsync(file, [0, 1, 2]);
        await GitAsync("commit", "-qam", "binary");
        var delta = Assert.IsType<GitDefaultBranchDelta>(await service.GetNoUpstreamDefaultDeltaAsync(_root.FullName, branch));
        Assert.Null(await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
        await File.WriteAllTextAsync(file, "initial\n");
        for (var i = 0; i < 121; i++)
            await File.WriteAllTextAsync(Path.Combine(_root.FullName, $"extra-{i}.txt"), "one\n");
        await GitAsync("add", "--", ".");
        await GitAsync("commit", "-qm", "many files");
        delta = Assert.IsType<GitDefaultBranchDelta>(await service.GetNoUpstreamDefaultDeltaAsync(_root.FullName, branch));
        Assert.Null(await service.GetRecordedBranchTotalsAsync(_root.FullName, branch, delta));
    }

    private async Task SetupAsync(string defaultBranch = "trunk", bool hasRemoteHead = true)
    {
        await GitAsync("init", "-qb", defaultBranch);
        await GitAsync("config", "user.name", "Fixture");
        await GitAsync("config", "user.email", "fixture@example.invalid");
        await GitAsync("config", "commit.gpgsign", "false");
        await GitAsync("config", "core.hooksPath", Path.Combine(_root.FullName, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "fixture.txt"), "initial\n");
        await GitAsync("add", "--", "fixture.txt");
        await GitAsync("commit", "-qm", "base");
        await GitAsync("remote", "add", "origin", Path.Combine(_root.FullName, ".no-remote"));
        await GitAsync("update-ref", $"refs/remotes/origin/{defaultBranch}", "HEAD");
        if (hasRemoteHead)
            await GitAsync("symbolic-ref", "refs/remotes/origin/HEAD", $"refs/remotes/origin/{defaultBranch}");
    }

    private async Task<string> GitAsync(params string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var command = new ProcessStartInfo("git") { WorkingDirectory = _root.FullName };
        foreach (var key in command.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            command.Environment.Remove(key);
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        command.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) command.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(command, null, limit.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _root.Delete(recursive: true);
}
