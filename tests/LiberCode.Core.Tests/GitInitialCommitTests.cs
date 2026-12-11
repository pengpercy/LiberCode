using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitInitialCommitTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-first-commit-");

    [Fact]
    public async Task PreviewDoesNotCreateIndexAndOnlySelectedLiteralFileEntersRootCommit()
    {
        await InitializeAsync();
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "initial[1].txt"), "selected\n");
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "initial1.txt"), "not selected\n");
        var index = Path.Combine(_directory.FullName, ".git", "index");
        var operation = new GitInitialCommit();

        var all = await operation.PrepareAsync(_directory.FullName, "Initial", paths: null);
        Assert.Equal(new[] { "initial1.txt", "initial[1].txt" }.Order(StringComparer.Ordinal),
            all.Plan!.Paths.Order(StringComparer.Ordinal));
        Assert.False(File.Exists(index));
        var selected = await operation.PrepareAsync(_directory.FullName, "Initial", ["initial[1].txt"]);
        Assert.Equal(new[] { "initial[1].txt" }, selected.Plan!.Paths);
        Assert.False(File.Exists(index));
        Assert.Equal(GitInitialCommitStatus.Committed,
            await operation.ExecuteAsync(selected.Plan, () => true));
        Assert.Equal("selected", await GitAsync("show", "HEAD:initial[1].txt"));
        Assert.Single((await GitAsync("rev-list", "--parents", "-1", "HEAD")).Split(' '));
        Assert.Equal("?? initial1.txt", await GitAsync("status", "--porcelain"));
        Assert.Equal(GitInitialCommitStatus.Stale, await operation.ExecuteAsync(all.Plan, () => true));
        Assert.Equal("1", await GitAsync("rev-list", "--count", "HEAD"));
    }

    [Fact]
    public async Task RejectedHookDoesNotLeaveInitialFileStaged()
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, "initial.txt"), "hello\n");
        var hooks = _directory.CreateSubdirectory("fixture-hooks");
        await GitAsync("config", "core.hooksPath", hooks.FullName);
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, ".git", "info", "exclude"), "/fixture-hooks/\n");
        var hook = Path.Combine(hooks.FullName, "pre-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var operation = new GitInitialCommit();
        var selected = await operation.PrepareAsync(_directory.FullName, "Rejected", paths: null);
        Assert.NotNull(selected.Plan);
        Assert.Equal(GitInitialCommitStatus.Failed, await operation.ExecuteAsync(selected.Plan, () => true));
        Assert.Equal("?? initial.txt", await GitAsync("status", "--porcelain"));
        Assert.False(File.Exists(Path.Combine(_directory.FullName, ".git", "index")));
    }

    [Fact]
    public async Task ChangedFilesAndAnExistingStagingIndexAreNotOverwritten()
    {
        await InitializeAsync();
        var file = Path.Combine(_directory.FullName, "initial.txt");
        var index = Path.Combine(_directory.FullName, ".git", "index");
        await File.WriteAllTextAsync(file, "initial");
        var operation = new GitInitialCommit();
        var draft = (await operation.PrepareAsync(_directory.FullName, "Initial", paths: null)).Plan!;
        await File.WriteAllTextAsync(file, "another");
        Assert.Equal(GitInitialCommitStatus.Stale, await operation.ExecuteAsync(draft, () => true));
        Assert.False(File.Exists(index));
        var fresh = (await operation.PrepareAsync(_directory.FullName, "Initial", paths: null)).Plan!;
        await GitAsync("add", "--", "initial.txt");
        var indexBefore = await File.ReadAllBytesAsync(index);
        Assert.Equal(GitInitialCommitStatus.Stale, await operation.ExecuteAsync(fresh, () => true));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(index));
        Assert.Equal("A  initial.txt", await GitAsync("status", "--porcelain"));
        Assert.Equal("", await GitAsync("for-each-ref", "refs/heads/", "refs/libercode/initial/"));
    }

    private async Task InitializeAsync()
    {
        await GitAsync("init", "-qb", "main");
        await GitAsync("config", "user.name", "Fixture");
        await GitAsync("config", "user.email", "fixture@example.invalid");
        await GitAsync("config", "commit.gpgsign", "false");
        await GitAsync("config", "core.hooksPath", Path.Combine(_directory.FullName, ".no-hooks"));
    }

    private async Task<string> GitAsync(params string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var command = new ProcessStartInfo("git") { WorkingDirectory = _directory.FullName };
        foreach (var key in command.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            command.Environment.Remove(key);
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        command.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var argument in args) command.ArgumentList.Add(argument);
        var result = await ProjectMachine.RunProcessAsync(command, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
