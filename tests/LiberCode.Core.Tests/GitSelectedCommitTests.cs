using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitSelectedCommitTests : IDisposable
{
    private readonly DirectoryInfo _checkout = Directory.CreateTempSubdirectory("libercode-selected-commit-");
    private string Root => _checkout.FullName;
    private string GitDirectory => Path.Combine(Root, ".git");
    private string Index => Path.Combine(GitDirectory, "index");

    [Fact]
    public async Task SelectedCommitPreservesUnrelatedStashConflictsAndRunsTheRealHook()
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await Put("README.md", "stashed version\n");
        await Git("stash", "push", "-m", "fixture");
        await Put("README.md", "committed version\n");
        await Git("commit", "-qam", "change readme");
        var popped = await Run("stash", "pop");
        Assert.Equal(1, popped.ExitCode);
        Assert.False(File.Exists(Path.Combine(GitDirectory, "MERGE_HEAD")));
        var unmerged = (await Run("ls-files", "--unmerged", "-z")).StdOut;
        Assert.Equal(3, unmerged.Count(c => c == '\0'));
        var conflictedText = await File.ReadAllTextAsync(Path.Combine(Root, "README.md"));
        var parent = await Git("rev-parse", "HEAD");
        var service = new GitSelectedCommit();

        await Put("same.txt", "staged\n");
        await Git("add", "--", "same.txt");
        await Git("restore", "--source=HEAD", "--worktree", "--", "same.txt");
        var indexBefore = await File.ReadAllBytesAsync(Index);
        Assert.Equal(GitSelectedCommitStatus.NoChanges, (await service.PrepareAsync(Root, "Empty", ["same.txt"])).Status);
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(Index));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        Assert.Equal(GitSelectedCommitStatus.Unavailable,
            (await service.PrepareAsync(Root, "Do not commit conflict", ["README.md"])).Status);
        Assert.Equal(GitCommitPreparationStatus.Unsupported,
            (await new GitCommitPreparation().PrepareAsync(Root, "Whole index still blocked")).Status);

        File.Delete(Path.Combine(Root, "gone.txt"));
        var plan = Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "Remove gone", ["gone.txt"])).Plan);
        Assert.Equal(GitSelectedCommitStatus.Committed, await service.ExecuteAsync(plan, () => true));
        Assert.Equal("D\tgone.txt", await Git("show", "--pretty=", "--name-status", "HEAD"));
        Assert.Equal(unmerged, (await Run("ls-files", "--unmerged", "-z")).StdOut);
        Assert.Equal("staged", await Git("show", ":same.txt"));

        var hookDirectory = _checkout.CreateSubdirectory(".git/fixture-hooks");
        await Git("config", "core.hooksPath", hookDirectory.FullName);
        var hook = Path.Combine(hookDirectory.FullName, "pre-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nprintf 'formatted\\n' >> 'other[1].txt'\ngit add -- 'other[1].txt'\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await Put("other[1].txt", "other\n");
        await Put("other1.txt", "not selected\n");
        var beforeHook = await Git("rev-parse", "HEAD");
        var unselectedIndex = await IndexEntriesExcept("other[1].txt");
        Assert.Contains(unselectedIndex, row => row.EndsWith(" 0\tsame.txt", StringComparison.Ordinal));
        Assert.Equal(3, unselectedIndex.Count(row => row.EndsWith("\tREADME.md", StringComparison.Ordinal)));
        var newFile = Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "Add other", ["other[1].txt"])).Plan);
        Assert.Equal(GitSelectedCommitStatus.Committed, await service.ExecuteAsync(newFile, () => true));
        Assert.Equal(beforeHook, await Git("rev-parse", "HEAD~1"));
        Assert.Equal("other[1].txt", await Git("show", "--pretty=", "--name-only", "HEAD"));
        Assert.Equal("other\nformatted", await Git("show", "HEAD:other[1].txt"));
        Assert.Equal("other\nformatted", await Git("show", ":other[1].txt"));
        Assert.Equal(unselectedIndex, await IndexEntriesExcept("other[1].txt"));
        Assert.Equal("staged", await Git("show", ":same.txt"));
        Assert.Equal(unmerged, (await Run("ls-files", "--unmerged", "-z")).StdOut);
        Assert.Equal(conflictedText, await File.ReadAllTextAsync(Path.Combine(Root, "README.md")));
        Assert.Equal("not selected\n", await File.ReadAllTextAsync(Path.Combine(Root, "other1.txt")));
        Assert.Equal("", await Git("for-each-ref", "--format=%(refname)", "refs/libercode/selected/"));
    }

    [Fact]
    public async Task SelectedSummaryKeepsLiteralPathsAndTheOriginalFileSnapshot()
    {
        await InitializeAsync();
        const string literal = "selected[1].txt", similar = "selected1.txt";
        await Put(literal, "literal\n");
        await Put(similar, "pattern match\n");
        var before = await File.ReadAllBytesAsync(Index);
        var head = await Git("rev-parse", "HEAD");
        var service = new GitSelectedCommit();
        var draft = Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "Draft")).Plan);
        Assert.Null(draft.Select([], "Nothing"));
        Assert.Null(draft.Select([literal], " \t"));
        Assert.Null(draft.Select([literal], "invalid\0message"));
        Assert.Null(draft.Select(["selected*.txt"], "Not a literal candidate"));
        var preview = Assert.IsType<GitSelectedCommitPlan>(draft.Select([literal], "Add literal path"));
        Assert.Equal(literal, Assert.Single(preview.Paths));
        Assert.Equal("Add literal path", preview.Message);
        Assert.Equal(similar, Assert.Single(draft.Select([similar], "Other")!.Paths));
        Assert.Equal(literal, Assert.Single(preview.Paths));
        Assert.Equal("", await Git("diff", "--cached", "--name-only"));
        Assert.Equal(before, await File.ReadAllBytesAsync(Index));

        await Put(literal, "changed\n");
        Assert.Equal(GitSelectedCommitStatus.Stale, await service.ExecuteAsync(preview, () => true));
        Assert.Equal(head, await Git("rev-parse", "HEAD"));
        Assert.Equal(before, await File.ReadAllBytesAsync(Index));
    }

    [Fact]
    public async Task SwitchingToSiblingAtSameCommitInvalidatesTheConfirmedSelection()
    {
        await InitializeAsync();
        var parent = await Git("rev-parse", "HEAD");
        await Git("branch", "sibling");
        await Put("other.txt", "selected file\n");
        var service = new GitSelectedCommit();
        var draft = Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "Selected", ["other.txt"])).Plan);
        var confirmed = Assert.IsType<GitSelectedCommitPlan>(draft.Select(["other.txt"], "Selected local commit"));

        await Git("switch", "sibling");
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        var siblingIndex = await File.ReadAllBytesAsync(Index);
        Assert.Equal(GitSelectedCommitStatus.Stale, await service.ExecuteAsync(confirmed, () => true));
        Assert.Equal("refs/heads/sibling", await Git("symbolic-ref", "HEAD"));
        Assert.Equal(parent, await Git("rev-parse", "refs/heads/main"));
        Assert.Equal(parent, await Git("rev-parse", "refs/heads/sibling"));
        Assert.Equal(siblingIndex, await File.ReadAllBytesAsync(Index));
        Assert.Equal("selected file\n", await File.ReadAllTextAsync(Path.Combine(Root, "other.txt")));
        Assert.Equal("?? other.txt", await Git("status", "--porcelain"));
        Assert.Equal("", await Git("for-each-ref", "--format=%(refname)", "refs/libercode/selected/"));
    }

    [Fact]
    public async Task RealMergeRebaseAndRejectedHookNeverPublishOrReplaceTheIndex()
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await Git("switch", "-c", "other");
        await Put("README.md", "other branch\n");
        await Git("commit", "-qam", "other branch");
        await Git("switch", "main");
        await Put("README.md", "local branch\n");
        await Git("commit", "-qam", "local branch");
        Assert.Equal(1, (await Run("merge", "--no-edit", "other")).ExitCode);
        var parent = await Git("rev-parse", "HEAD");
        var merge = Path.Combine(GitDirectory, "MERGE_HEAD");
        var mergeHead = await File.ReadAllTextAsync(merge);
        var indexBefore = await File.ReadAllBytesAsync(Index);
        await Put("new.txt", "selected\n");
        var service = new GitSelectedCommit();
        Assert.Equal(GitSelectedCommitStatus.Unavailable, (await service.PrepareAsync(Root, "During merge", ["new.txt"])).Status);
        Assert.Equal(mergeHead, await File.ReadAllTextAsync(merge));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(Index));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        await Git("merge", "--abort");
        Assert.Equal(1, (await Run("rebase", "other")).ExitCode);
        var rebaseDirectory = Path.Combine(GitDirectory, "rebase-merge");
        Assert.True(Directory.Exists(rebaseDirectory));
        indexBefore = await File.ReadAllBytesAsync(Index);
        var rebaseHead = await Git("rev-parse", "HEAD");
        Assert.Equal(GitSelectedCommitStatus.Unavailable, (await service.PrepareAsync(Root, "During rebase", ["new.txt"])).Status);
        Assert.True(Directory.Exists(rebaseDirectory));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(Index));
        Assert.Equal(rebaseHead, await Git("rev-parse", "HEAD"));
        await Git("rebase", "--abort");

        var hooks = _checkout.CreateSubdirectory(".git/fixture-hooks");
        await Git("config", "core.hooksPath", hooks.FullName);
        var hook = Path.Combine(hooks.FullName, "pre-commit");
        await File.WriteAllTextAsync(hook, "#!/bin/sh\nexit 1\n");
        File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var plan = Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "Reject", ["new.txt"])).Plan);
        indexBefore = await File.ReadAllBytesAsync(Index);
        Assert.Equal(GitSelectedCommitStatus.RetryableRejection, await service.ExecuteAsync(plan, () => true));
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(Index));
        Assert.Equal(parent, await Git("rev-parse", "HEAD"));
        Assert.Equal("?? new.txt", await Git("status", "--porcelain"));
    }

    [Fact]
    public async Task SelectedCommitRetrySnapshotIncludesExcludedFilesAndCheckout()
    {
        await InitializeAsync();
        await Put("include.txt", "include\n");
        await Put("exclude.txt", "exclude\n");
        var service = new GitSelectedCommit();
        async Task<GitSelectedCommitPlan> Capture() =>
            Assert.IsType<GitSelectedCommitPlan>((await service.PrepareAsync(Root, "suggested")).Plan);
        var original = await Capture();
        Assert.True((await Capture()).MatchesSnapshot(original));
        await Put("exclude.txt", "new contents\n");
        Assert.False((await Capture()).MatchesSnapshot(original));
        await Put("exclude.txt", "exclude\n");
        Assert.True((await Capture()).MatchesSnapshot(original));
        await Git("add", "exclude.txt");
        Assert.False((await Capture()).MatchesSnapshot(original));
        var staged = await Capture();
        await Git("switch", "-c", "different");
        Assert.False((await Capture()).MatchesSnapshot(staged));
    }

    private async Task InitializeAsync()
    {
        await Git("init", "-qb", "main");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(GitDirectory, "no-hooks"));
        await Put("README.md", "readme base\n");
        await Put("same.txt", "same\n");
        await Put("gone.txt", "gone\n");
        await Git("add", ".");
        await Git("commit", "-qm", "base");
    }

    private async Task<string[]> IndexEntriesExcept(string path) =>
        (await Git("ls-files", "--stage", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(row => !row.EndsWith("\t" + path, StringComparison.Ordinal)).ToArray();

    private Task Put(string file, string content) => File.WriteAllTextAsync(Path.Combine(Root, file), content);

    private async Task<string> Git(params string[] args)
    {
        var result = await Run(args);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private async Task<(int ExitCode, string StdOut, string StdErr)> Run(params string[] args)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var command = new ProcessStartInfo("git") { WorkingDirectory = Root };
        foreach (var key in command.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            command.Environment.Remove(key);
        command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        command.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) command.ArgumentList.Add(arg);
        return await ProjectMachine.RunProcessAsync(command, null, limit.Token);
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
