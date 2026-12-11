using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class AutomaticWorktreeCleanupTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-cleanup-safety-");

    [Fact]
    public async Task CleanupReportsStagedAndRenamedFileCountsWithoutChangingTheIndex()
    {
        var (manager, workspace) = await CreateAsync();
        var path = workspace.ProjectPath;
        var tracked = Path.Combine(path, "tracked.txt");
        await File.WriteAllTextAsync(tracked, "real staged content");
        await Git(path, "add", "--", "tracked.txt");
        var indexBefore = await Git(path, "show", ":tracked.txt");
        var staged = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
        Assert.True(staged.Message.Contains("Has uncommitted changes (1 file)", StringComparison.Ordinal),
            "The cleanup blocker reports one staged file instead of a generic local-changes reason.");
        Assert.Equal(indexBefore, await Git(path, "show", ":tracked.txt"));
        Assert.Equal("real staged content", await File.ReadAllTextAsync(tracked));

        await Git(path, "checkout", "HEAD", "--", "tracked.txt");
        await Git(path, "config", "status.renames", "true");
        var moved = OperatingSystem.IsWindows() ? "renamed with spaces.txt" : "renamed\nwith spaces.txt";
        await Git(path, "mv", "--", "tracked.txt", moved);
        await File.WriteAllTextAsync(Path.Combine(path, "untracked note.txt"), "keep this too");
        var before = await Git(path, "status", "--porcelain", "-z", "--untracked-files=all");
        var multiple = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
        Assert.Contains("Has uncommitted changes (2 files)", multiple.Message, StringComparison.Ordinal);
        Assert.Equal(before, await Git(path, "status", "--porcelain", "-z", "--untracked-files=all"));
        Assert.True(File.Exists(Path.Combine(path, moved)));
        Assert.True(Directory.Exists(workspace.Root));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("linked")]
    [InlineData("nested")]
    public async Task CleanupDoesNotScanAWorktreeWithALockedIndex(string location)
    {
        var (_, workspace) = await CreateAsync();
        var root = location == "linked" ? workspace.ProjectPath : workspace.Checkouts[0].Source;
        var current = location == "nested" ? Directory.CreateDirectory(Path.Combine(root, "nested")).FullName : root;
        await Git(root, "config", "filter.cleanup-probe.clean", "echo observed >> .filter-runs; cat");
        await File.WriteAllTextAsync(Path.Combine(root, ".gitattributes"), "asset.bin filter=cleanup-probe\n");
        await File.AppendAllTextAsync(Path.Combine(root, ".gitignore"), "\n.filter-runs\n");
        var asset = Path.Combine(current, "asset.bin");
        await File.WriteAllTextAsync(asset, "stable filtered asset\n");
        await Git(root, "add", "--", ".gitattributes", ".gitignore", Path.GetRelativePath(root, asset));
        await Git(root, "commit", "-qm", "clean filter fixture");
        File.SetLastWriteTimeUtc(asset, DateTime.UtcNow.AddHours(-1));
        var observations = Path.Combine(root, ".filter-runs");
        File.Delete(observations);
        var lockPath = (await Git(current, "rev-parse", "--path-format=absolute", "--git-path", "index")) + ".lock";
        await File.WriteAllTextAsync(lockPath, "held by another process");
        var scans = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, environment, token) =>
        {
            if (executable == "git" && args.FirstOrDefault() == "status") Interlocked.Increment(ref scans);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, environment);
        });
        var manager = new WorktreeManager(machine);
        var branch = await Git(current, "branch", "--show-current");
        var tip = await Git(current, "rev-parse", "HEAD");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var kept = await manager.CleanupBlockerAsync(current, branch, tip, null, [], timeout.Token);
        Assert.True(kept?.Contains("Git index is locked", StringComparison.Ordinal) == true &&
            scans == 0 && !File.Exists(observations),
            "A locked checkout index is reported before Git status or its clean filter runs.");
        Assert.Equal("held by another process", await File.ReadAllTextAsync(lockPath));

        File.Delete(lockPath);
        Assert.Null(await manager.CleanupBlockerAsync(current, branch, tip, null, [], timeout.Token));
        Assert.Equal(1, scans);
        Assert.Contains("observed", await File.ReadAllTextAsync(observations));
        Assert.Equal("stable filtered asset\n", await File.ReadAllTextAsync(asset));
    }

    [Fact]
    public async Task UnchangedCleanupRequiresTheProjectsCurrentBranchToRetainTheCheckoutCommit()
    {
        var (_, workspace) = await CreateAsync();
        var source = workspace.Checkouts[0].Source;
        var statusScans = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, environment, token) =>
        {
            if (executable == "git" && args.FirstOrDefault() == "status") Interlocked.Increment(ref statusScans);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, environment);
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"), machine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        Task<bool> Eligible() => manager.MeetsGitCleanupRuleAsync(workspace, unchanged: true, integrated: false, timeout.Token);

        Assert.True(await Eligible());
        await Git(source, "switch", "--detach");
        Assert.True(!await Eligible(),
            "An unchanged checkout is kept when the project has no current local branch.");
        await Git(source, "switch", "--orphan", "unrelated");
        await Git(source, "commit", "-qm", "independent project history", "--allow-empty");
        Assert.False(await Eligible());
        Assert.True(Directory.Exists(workspace.ProjectPath));

        await Git(source, "switch", "main");
        await Git(source, "commit", "-qm", "same project branch advances", "--allow-empty");
        Assert.True(await Eligible());
        Assert.Equal(0, statusScans);
    }

    [Fact]
    public async Task AutomaticCleanupKeepsIgnoredLocalDataThatGitStatusOmits()
    {
        var (manager, workspace) = await CreateAsync();
        var file = Path.Combine(workspace.ProjectPath, "session.local");
        File.WriteAllText(file, "user's local scratch work");
        Assert.Empty(await Git(workspace.ProjectPath, "status", "--porcelain", "--untracked-files=all"));

        var checkout = Assert.Single(workspace.Checkouts);
        Assert.Null(await new WorktreeManager().CleanupBlockerAsync(workspace.ProjectPath, workspace.Branch,
            checkout.BaseCommit, null, [], CancellationToken.None));
        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
        Assert.Contains("ignored local files", error.Message);
        Assert.Equal("user's local scratch work", File.ReadAllText(file));
        Assert.Equal(workspace.Branch, await Git(workspace.ProjectPath, "branch", "--show-current"));
    }

    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task AutomaticCleanupKeepsDirtyTrackedFilesHiddenByIndexFlags(string indexFlag)
    {
        var (manager, workspace) = await CreateAsync();
        await Git(workspace.ProjectPath, "update-index", indexFlag, "--", "tracked.txt");
        var file = Path.Combine(workspace.ProjectPath, "tracked.txt");
        File.WriteAllText(file, "local text that status does not report");
        Assert.Empty(await Git(workspace.ProjectPath, "status", "--porcelain", "--untracked-files=all"));

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
        Assert.Contains("hidden from Git status", error.Message);
        Assert.Equal("local text that status does not report", File.ReadAllText(file));
    }

    [Fact]
    public async Task AutomaticCleanupStillRemovesCleanSparseCheckout()
    {
        var (manager, workspace) = await CreateAsync();
        await Git(workspace.ProjectPath, "sparse-checkout", "set", "--no-cone", "/.gitignore");
        Assert.False(File.Exists(Path.Combine(workspace.ProjectPath, "tracked.txt")));
        Assert.Contains("S tracked.txt", await Git(workspace.ProjectPath, "ls-files", "-v"));
        var rules = await ProjectMachine.Local.RunAsync(workspace.ProjectPath, "git",
            ["sparse-checkout", "check-rules", "-z"], CancellationToken.None, "tracked.txt\0");
        if (rules.ExitCode != 0)
        {
            var blocked = await Assert.ThrowsAsync<IOException>(() =>
                manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
            Assert.Contains("Could not verify sparse checkout rules", blocked.Message);
            Assert.True(Directory.Exists(workspace.Root));
            Assert.False(File.Exists(Path.Combine(workspace.ProjectPath, "tracked.txt")));
            return;
        }

        await manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true);
        Assert.False(Directory.Exists(workspace.Root));
        Assert.True(File.Exists(Path.Combine(workspace.Checkouts[0].Source, "tracked.txt")));
    }

    [Fact]
    public async Task AutomaticCleanupRechecksHiddenFilesAfterWholeWorkspacePreflight()
    {
        var (_, workspace) = await CreateAsync();
        var late = Path.Combine(workspace.ProjectPath, "late.local");
        int reads = 0;
        var injectedMachine = new ProjectMachine(command: async (directory, executable, arguments, input, environment, token) =>
        {
            var result = await ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
            if (directory == workspace.ProjectPath && executable == "git" && arguments.LastOrDefault() == "HEAD^{commit}" &&
                ++reads == 2)
                File.WriteAllText(late, "saved while cleanup was inspecting the checkout");
            return result;
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"), injectedMachine);
        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));
        Assert.Contains("ignored local files", error.Message);
        Assert.Equal("saved while cleanup was inspecting the checkout", File.ReadAllText(late));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonForcedGitRemoveKeepsEditsMadeAfterTheFinalLocalCheck(bool tracked)
    {
        var (_, workspace) = await CreateAsync();
        var checkout = Assert.Single(workspace.Checkouts);
        var relative = tracked ? "tracked.txt" : "last-moment.txt";
        var path = Path.Combine(checkout.Path, relative);
        var before = await Git(checkout.Path, "rev-parse", "HEAD");
        const string newContents = "user data written immediately before the final Git remove\n";
        var removalCalls = 0;

        var machine = new ProjectMachine(command: async (directory, executable, arguments, input, environment, token) =>
        {
            if (executable == "git" && arguments.Count >= 2 && arguments[0] == "worktree" && arguments[1] == "remove")
            {
                Assert.Equal(checkout.Source, directory);
                Assert.Equal(new[] { "worktree", "remove", "--", checkout.Path }, arguments);
                Assert.Equal(1, ++removalCalls);
                // Both the whole-workspace preflight and the final app recheck have
                // passed. Let the real non-forced Git command inspect this new data.
                File.WriteAllText(path, newContents);
            }

            return await ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"), machine);

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: true, CancellationToken.None, automatic: true));

        Assert.Contains("Git kept the worktree", error.Message);
        Assert.True(error.Message.Contains("contains modified or untracked files", StringComparison.Ordinal),
            "The late-write cleanup refusal explains Git's actual modified-file blocker.");
        Assert.DoesNotContain("--force", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, removalCalls);
        Assert.Equal(newContents, File.ReadAllText(path));
        Assert.Equal(before, await Git(checkout.Path, "rev-parse", "HEAD"));
        Assert.Contains(relative, await Git(checkout.Path, "status", "--porcelain", "--untracked-files=all"));
        Assert.Contains($"branch refs/heads/{workspace.Branch}", await Git(checkout.Source, "worktree", "list", "--porcelain"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentCleanupRechecksThePreviouslyManagedNestedPath(bool replaceChild)
    {
        var (_, original) = await CreateAsync("nested checkout/*");
        var parent = Assert.Single(original.Checkouts);
        var childPath = Path.Combine(parent.Path, "nested checkout"); // Contents ignored by the parent.
        var childSource = _temp.CreateSubdirectory("child-source").FullName;
        var foreignSource = _temp.CreateSubdirectory("foreign-source").FullName;
        await SeedCheckout(childSource, "owned child");
        await SeedCheckout(foreignSource, "separately owned child");
        await Git(childSource, "worktree", "add", "-b", original.Branch, "--", childPath, "HEAD");
        var child = new ManagedCheckout(childSource, childPath, await Git(childSource, "rev-parse", "HEAD"), "none", null);
        var workspace = original with { Checkouts = [parent, child] };
        var attempts = new List<string>();
        var machine = new ProjectMachine(command: async (directory, executable, arguments, input, environment, token) =>
        {
            bool removing = executable == "git" && arguments.Take(2).SequenceEqual(["worktree", "remove"]);
            if (removing)
            {
                var checkout = arguments[^1];
                Assert.Equal(new[] { "worktree", "remove", "--", checkout }, arguments);
                Assert.Contains(checkout, new[] { childPath, parent.Path });
                attempts.Add(checkout);
            }
            var result = await ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
            if (replaceChild && removing && arguments[^1] == childPath && result.ExitCode == 0)
                await Git(foreignSource, "worktree", "add", "-b", "different-owner", "--", childPath, "HEAD");
            return result;
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"), machine);

        if (!replaceChild)
        {
            await manager.RemoveAsync(workspace, new(), allowCustomCommand: false, CancellationToken.None, automatic: true);
            Assert.Equal(new[] { childPath, parent.Path }, attempts);
            Assert.False(Directory.Exists(workspace.Root));
            return;
        }

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(workspace, new(), allowCustomCommand: false, CancellationToken.None, automatic: true));
        Assert.Contains("nested checkout path", error.Message);
        Assert.Equal(new[] { childPath }, attempts);
        Assert.Equal("separately owned child", File.ReadAllText(Path.Combine(childPath, "tracked.txt")));
        Assert.Equal("different-owner", await Git(childPath, "branch", "--show-current"));
        Assert.Contains("branch refs/heads/different-owner", await Git(foreignSource, "worktree", "list", "--porcelain"));
        Assert.Equal(workspace.Branch, await Git(parent.Path, "branch", "--show-current"));

        static async Task SeedCheckout(string source, string marker)
        {
            await Git(source, "init", "-b", "main");
            await Git(source, "config", "user.name", "Fixture");
            await Git(source, "config", "user.email", "fixture@example.invalid");
            await Git(source, "config", "commit.gpgsign", "false");
            await Git(source, "config", "core.hooksPath", Path.Combine(source, ".no-hooks"));
            File.WriteAllText(Path.Combine(source, "tracked.txt"), marker);
            await Git(source, "add", "--", "tracked.txt");
            await Git(source, "commit", "-m", "base");
        }
    }

    [Fact]
    public async Task NonForcedCleanupAndOwnershipKeepBothDirtyCheckoutsAndTheirMetadata()
    {
        var (_, record) = await CreateAsync();
        var checkout = Assert.Single(record.Checkouts);
        var head = await Git(checkout.Path, "rev-parse", "HEAD");
        var registration = await Git(checkout.Source, "worktree", "list", "--porcelain");
        var originalBytes = new byte[] { 0, 42, 127, 128, 255 };
        var replacementBytes = new byte[] { 255, 128, 1, 0 };
        var attempts = 0;

        var audit = new ProjectMachine(command: async (directory, executable, arguments, input, environment, token) =>
        {
            Assert.Equal("git", executable);
            Assert.True(ProjectMachine.Local.Contains(_temp.FullName, directory));
            if (arguments.Take(2).SequenceEqual(["worktree", "remove"]))
            {
                Assert.Equal(1, ++attempts);
                Assert.Equal(checkout.Source, directory);
                Assert.Equal(new[] { "worktree", "remove", "--", checkout.Path }, arguments);
                // Inject all three kinds together after the app's final check.
                // Git still has to refuse the exact command it receives.
                await WriteDirty(checkout.Path, "original", originalBytes);
            }
            else
            {
                Assert.True(arguments.Take(2).SequenceEqual(["worktree", "list"]) ||
                    arguments[0] is "rev-parse" or "symbolic-ref" or "status" or "ls-files" or "merge-base",
                    "Safety guards must not try another write command.");
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, arguments, token, input, environment);
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"), audit);

        var dirty = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(record, new(), allowCustomCommand: false, default, automatic: true));
        Assert.Contains("Git kept the worktree", dirty.Message);
        Assert.Equal(1, attempts);
        Assert.Equal(registration, await Git(checkout.Source, "worktree", "list", "--porcelain"));
        await AssertDirty(checkout.Path, "original", originalBytes, head);

        // The test owns all paths. Move the genuine dirty checkout, then put an
        // unrelated clone (same branch spelling and commit) at its former path.
        var renamed = Path.Combine(_temp.FullName, "moved fixture");
        await Git(checkout.Source, "worktree", "move", "--", checkout.Path, renamed);
        await Git(_temp.FullName, "clone", "--no-hardlinks", "--branch", record.Branch, "--", checkout.Source, checkout.Path);
        await WriteDirty(checkout.Path, "replacement", replacementBytes);
        var movedRegistration = await Git(checkout.Source, "worktree", "list", "--porcelain");
        Assert.Contains("branch refs/heads/" + record.Branch, movedRegistration);
        Assert.Contains((await new GitWorkspaceService().ListWorktreesAsync(checkout.Source)), item =>
            ProjectMachine.Local.SamePath(item.Path, renamed) && item.Branch == record.Branch && item.HeadSha == head);

        await Assert.ThrowsAsync<IOException>(() => manager.IsPresentAsync(record, default));
        await Assert.ThrowsAsync<IOException>(() => manager.RestoreAsync(record, new(), default));
        var foreign = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(record, new(), allowCustomCommand: false, default, automatic: true));
        Assert.Contains("Git does not own the expected checkout", foreign.Message);
        Assert.Equal(1, attempts); // The replacement never gets as far as worktree remove.
        Assert.Equal(movedRegistration, await Git(checkout.Source, "worktree", "list", "--porcelain"));
        await AssertDirty(renamed, "original", originalBytes, head);
        await AssertDirty(checkout.Path, "replacement", replacementBytes, head);
        Assert.Equal("original text", (await File.ReadAllTextAsync(Path.Combine(checkout.Source, "tracked.txt"))).Trim());

        static async Task WriteDirty(string path, string identity, byte[] bytes)
        {
            var tracked = Path.Combine(path, "tracked.txt");
            await File.WriteAllTextAsync(tracked, identity + " staged");
            await Git(path, "add", "--", "tracked.txt");
            await File.WriteAllTextAsync(tracked, identity + " unstaged");
            await File.WriteAllBytesAsync(Path.Combine(path, "untracked.bin"), bytes);
        }

        async Task AssertDirty(string path, string identity, byte[] bytes, string expectedHead)
        {
            Assert.Equal(identity + " staged", await Git(path, "show", ":tracked.txt"));
            Assert.Equal(identity + " unstaged", await File.ReadAllTextAsync(Path.Combine(path, "tracked.txt")));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(path, "untracked.bin")));
            var status = await Git(path, "status", "--porcelain", "--untracked-files=all");
            Assert.Contains("MM tracked.txt", status);
            Assert.Contains("?? untracked.bin", status);
            Assert.Equal(expectedHead, await Git(path, "rev-parse", "HEAD"));
            Assert.Equal(record.Branch, await Git(path, "branch", "--show-current"));
        }
    }

    private async Task<(ManagedProjectWorktrees Manager, ManagedProjectWorktree Workspace)> CreateAsync(string? extraIgnore = null)
    {
        var checkout = _temp.CreateSubdirectory("checkout").FullName;
        await Git(checkout, "init", "-b", "main");
        await Git(checkout, "config", "user.name", "Fixture");
        await Git(checkout, "config", "user.email", "fixture@example.invalid");
        await Git(checkout, "config", "commit.gpgsign", "false");
        await Git(checkout, "config", "core.hooksPath", Path.Combine(checkout, ".no-hooks"));
        File.WriteAllText(Path.Combine(checkout, "tracked.txt"), "original text\n");
        File.WriteAllText(Path.Combine(checkout, ".gitignore"), "*.local\n" + (extraIgnore is null ? "" : extraIgnore + "\n"));
        await Git(checkout, "add", "--", ".");
        await Git(checkout, "commit", "-m", "base");
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"));
        var workspace = await manager.CreateAsync(checkout, new(), null, "fixture", "main", CancellationToken.None);
        return (manager, workspace);
    }

    private static async Task<string> Git(string checkout, params string[] arguments)
    {
        var output = await ProjectMachine.Local.RunAsync(checkout, "git", arguments, CancellationToken.None);
        Assert.True(output.ExitCode == 0, output.StdErr);
        return output.StdOut.Trim();
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
