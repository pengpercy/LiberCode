using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class AutomaticWorktreeCleanupTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-cleanup-safety-");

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
