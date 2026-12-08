using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3LocalVcsRefreshBoundaryTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-vcs-refresh-");
    private readonly GitWorkspaceService _workspace = new();

    [Fact]
    public async Task NativeBranchReadsObserveExternalCheckoutDetachAndNonRepositorySeparately()
    {
        var checkout = await InitializeAsync();
        var outside = _root.CreateSubdirectory("outside").FullName;
        Assert.Equal("main", await _workspace.GetCurrentBranchAsync(checkout));
        Assert.Null(await _workspace.GetCurrentBranchAsync(outside));
        Assert.Null(await _workspace.GetRepositoryRootAsync(outside));

        await Git(checkout, "checkout", "-qb", "fixture-topic");
        Assert.Equal("fixture-topic", await _workspace.GetCurrentBranchAsync(checkout));
        await Git(checkout, "checkout", "-q", "--detach", "HEAD");
        Assert.Equal("HEAD", await _workspace.GetCurrentBranchAsync(checkout));
        Assert.Equal(checkout, await _workspace.GetRepositoryRootAsync(checkout));
        await Git(checkout, "checkout", "-q", "main");
        Assert.Equal("main", await _workspace.GetCurrentBranchAsync(checkout));
    }

    [Fact]
    public async Task NativeChangesTotalsRefreshAfterSameBranchCommitAndSoftReset()
    {
        var checkout = await InitializeAsync();
        await File.WriteAllTextAsync(Path.Combine(checkout, "sample.txt"), "base\nmore\n");
        await AssertTotals(checkout, 1, "sample.txt");
        await Git(checkout, "add", "--", "sample.txt");
        await Git(checkout, "commit", "-qm", "another local commit");
        await AssertTotals(checkout, 0, null);
        await Git(checkout, "reset", "--soft", "HEAD~1");
        await AssertTotals(checkout, 1, "sample.txt");
        Assert.Equal("main", await _workspace.GetCurrentBranchAsync(checkout));
    }

    private async Task AssertTotals(string checkout, int added, string? path)
    {
        var files = await _workspace.GetWorkspaceFileDiffsAsync(checkout);
        Assert.Equal(added, files.Sum(file => file.AddedLines));
        Assert.Equal(0, files.Sum(file => file.RemovedLines));
        if (path is null) Assert.Empty(files);
        else Assert.Equal(path, Assert.Single(files).RelativePath);
    }

    private async Task<string> InitializeAsync()
    {
        var checkout = _root.CreateSubdirectory("checkout").FullName;
        await Git(checkout, "init", "-q", "-b", "main");
        await File.WriteAllTextAsync(Path.Combine(checkout, "sample.txt"), "base\n");
        await Git(checkout, "add", "--", "sample.txt");
        await Git(checkout, "commit", "-qm", "base");
        return checkout;
    }

    private async Task Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_TEMPLATE_DIR"] = _root.CreateSubdirectory("empty-template").FullName;
        foreach (var argument in new[] { "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                     "-c", "commit.gpgsign=false", "-c", "core.hooksPath=.fixture-disabled-hooks" }.Concat(arguments))
            start.ArgumentList.Add(argument);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
