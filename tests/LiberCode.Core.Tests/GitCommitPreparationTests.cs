using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitCommitPreparationTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-commit-plan-");
    private readonly GitCommitPreparation _preparation = new();
    private string? _canonicalPath;
    private string Root => _canonicalPath ?? _fixture.FullName;
    private string GitDirectory => Path.Combine(Root, ".git");
    private string Index => Path.Combine(GitDirectory, "index");

    [PosixFact]
    public async Task PreparationPreservesPartialStagingUnstagedFilesObjectsAndHooks()
    {
        var parent = await InitializeAsync();
        await Put("partial.txt", "already staged\n");
        await Git("add", "--", "partial.txt");
        await Put("partial.txt", "later worktree change\n");
        await Put("other.txt", "still completely unstaged\n");
        var marker = Path.Combine(Root, "hook-marker");
        var hook = Path.Combine(GitDirectory, "hooks", "pre-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nprintf unexpected >hook-marker\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var index = File.ReadAllBytes(Index);
        var objects = ObjectInventory();

        var outcome = await _preparation.PrepareAsync(Root, "保留暂存\n\nExact message");
        Assert.Equal(GitCommitPreparationStatus.Ready, outcome.Status);
        var plan = Assert.IsType<GitPreparedCommit>(outcome.Plan);
        Assert.Equal("refs/heads/fixture", plan.Branch);
        Assert.Equal(parent, plan.ParentCommit);
        Assert.Equal("保留暂存\n\nExact message", plan.Message);
        Assert.Equal(new GitPreparedStagedFile("M", "partial.txt"), Assert.Single(plan.StagedFiles));
        Assert.Equal(GitCommitPreparationStatus.Ready, await _preparation.RevalidateAsync(plan));

        Assert.Equal(index, File.ReadAllBytes(Index));
        Assert.Equal(objects, ObjectInventory());
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        Assert.Equal("already staged", await Git("show", ":partial.txt"));
        Assert.Equal("later worktree change\n", await File.ReadAllTextAsync(Path.Combine(Root, "partial.txt")));
        Assert.Equal("still completely unstaged\n", await File.ReadAllTextAsync(Path.Combine(Root, "other.txt")));
        Assert.False(File.Exists(marker));
        Assert.False(File.Exists(Index + ".lock"));
    }

    [PosixFact]
    public async Task DeclineAndStaleReviewPreserveExactIndexAndDoNotChangeBranch()
    {
        var parent = await InitializeAsync();
        Assert.Equal(GitCommitPreparationStatus.NoStagedChanges, (await _preparation.PrepareAsync(Root, "Valid")).Status);
        var clean = File.ReadAllBytes(Index);
        foreach (var invalid in new[] { "", "\nOnly body", "Embedded \0 NUL", "Invalid \ud800" })
            Assert.Equal(GitCommitPreparationStatus.InvalidMessage,
                (await _preparation.PrepareAsync(Root, invalid)).Status);
        Assert.Equal(clean, File.ReadAllBytes(Index));

        await Put("partial.txt", "one\n");
        await Git("add", "--", "partial.txt");
        var plan = Assert.IsType<GitPreparedCommit>((await _preparation.PrepareAsync(Root, "Review one")).Plan);
        await Put("partial.txt", "new staged result\n");
        await Git("add", "--", "partial.txt");
        await Put("partial.txt", "different worktree result\n");
        var concurrent = File.ReadAllBytes(Index);
        var objects = ObjectInventory();

        Assert.Equal(GitCommitPreparationStatus.Stale, await _preparation.RevalidateAsync(plan));
        Assert.Equal(concurrent, File.ReadAllBytes(Index));
        Assert.Equal(objects, ObjectInventory());
        Assert.Equal("new staged result", await Git("show", ":partial.txt"));
        Assert.Equal("different worktree result\n", await File.ReadAllTextAsync(Path.Combine(Root, "partial.txt")));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
    }

    [PosixFact]
    public async Task ForeignLockOperationMarkerAndUnmergedStagesAreRefusedWithoutWrites()
    {
        var parent = await InitializeAsync();
        await Put("partial.txt", "ready\n");
        await Git("add", "--", "partial.txt");
        var plan = Assert.IsType<GitPreparedCommit>((await _preparation.PrepareAsync(Root, "Normal changes")).Plan);
        var index = File.ReadAllBytes(Index);
        await File.WriteAllTextAsync(Index + ".lock", "external writer");
        Assert.Equal(GitCommitPreparationStatus.IndexBusy, await _preparation.RevalidateAsync(plan));
        Assert.Equal(GitCommitPreparationStatus.IndexBusy, (await _preparation.PrepareAsync(Root, "No lock overwrite")).Status);
        Assert.Equal("external writer", await File.ReadAllTextAsync(Index + ".lock"));
        Assert.Equal(index, File.ReadAllBytes(Index));
        File.Delete(Index + ".lock");

        var merge = Path.Combine(GitDirectory, "MERGE_HEAD");
        await File.WriteAllTextAsync(merge, parent + "\n");
        Assert.Equal(GitCommitPreparationStatus.Unsupported, await _preparation.RevalidateAsync(plan));
        Assert.Equal(GitCommitPreparationStatus.Unsupported, (await _preparation.PrepareAsync(Root, "No merge commit")).Status);
        Assert.Equal(parent + "\n", await File.ReadAllTextAsync(merge));
        Assert.Equal(index, File.ReadAllBytes(Index));
        File.Delete(merge);

        var original = await Git("rev-parse", "HEAD:partial.txt");
        var staged = await Git("rev-parse", ":partial.txt");
        await RunGit(["update-index", "--index-info"],
            $"0 {new string('0', original.Length)}\tpartial.txt\n100644 {original} 1\tpartial.txt\n100644 {staged} 2\tpartial.txt\n");
        var conflicted = File.ReadAllBytes(Index);
        Assert.Equal(GitCommitPreparationStatus.Unsupported, (await _preparation.PrepareAsync(Root, "No unresolved commit")).Status);
        Assert.Equal(conflicted, File.ReadAllBytes(Index));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
    }

    [PosixFact]
    public async Task SameCommitOnDifferentBranchCannotReusePreparation()
    {
        var parent = await InitializeAsync();
        await Put("partial.txt", "stage me\n");
        await Git("add", "--", "partial.txt");
        var plan = Assert.IsType<GitPreparedCommit>((await _preparation.PrepareAsync(Root, "Original branch")).Plan);

        await Git("branch", "other", parent);
        await Git("symbolic-ref", "HEAD", "refs/heads/other");
        var index = File.ReadAllBytes(Index);
        Assert.Equal(GitCommitPreparationStatus.Stale, await _preparation.RevalidateAsync(plan));
        Assert.Equal(index, File.ReadAllBytes(Index));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        Assert.Equal("refs/heads/other", await Git("symbolic-ref", "HEAD"));
    }

    private async Task<string> InitializeAsync()
    {
        await Git("init", "-b", "fixture");
        _canonicalPath = await Git("rev-parse", "--show-toplevel");
        await Put("partial.txt", "initial\n");
        await Put("other.txt", "initial\n");
        await Git("add", "--", ".");
        await Git("commit", "-m", "disposable initial commit");
        return await Git("rev-parse", "HEAD");
    }

    private string[] ObjectInventory() => Directory.EnumerateFiles(Path.Combine(GitDirectory, "objects"), "*",
        SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
    private Task Put(string relative, string value) => File.WriteAllTextAsync(Path.Combine(Root, relative), value);
    private Task<string> Git(params string[] args) => RunGit(args);

    private async Task<string> RunGit(string[] args, string? input = null)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = Root };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        foreach (var arg in new[] { "-c", "user.name=Fixture", "-c", "user.email=fixture@example.com",
            "-c", "commit.gpgsign=false" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, input, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                Skip = "Exact checkout and index identity is implemented on Linux and macOS.";
        }
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
