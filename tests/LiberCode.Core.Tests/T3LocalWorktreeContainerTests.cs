using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>T3 15a3ce8 apps/server/src/project/worktreeContainer.test.ts:25–98.</summary>
public sealed class T3LocalWorktreeContainerTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-t3-container-");

    [Fact]
    public async Task IsTrueOnlyForAFolderOfWorktreesAroundMetadataThatIsNoCheckout()
    {
        var source = Create("source");
        await Git(source, "init", "-b", "develop");
        await CommitFixture(source);

        var container = await MakeContainer("container", coreBare: false, ".bare\u00a0");
        Assert.True(await LocalWorktreeContainer.IsContainerAsync(container), "NBSP in metadata path");
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(Path.Combine(container, "develop")), "linked checkout is not its container");
        var link = Path.Combine(_temp.FullName, "link");
        try
        {
            Directory.CreateSymbolicLink(link, container);
            Assert.True(await LocalWorktreeContainer.IsContainerAsync(link), "through symlink to the container");
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            // On a Windows host without symlink privileges, the other fixtures are still valid.
        }

        var bare = await MakeContainer("bare", coreBare: true);
        Assert.True(await LocalWorktreeContainer.IsContainerAsync(bare), "core.bare did not change classification");
        var fresh = await SeparateCheckout("fresh");
        await Git(fresh, "worktree", "add", "--orphan", "-b", "feature", "../fresh-feature");
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(fresh), "unborn checkout with an orphan worktree");

        var checkout = await SeparateCheckout("checkout");
        await CommitFixture(checkout);
        await Git(checkout, "worktree", "add", "worktrees/feature", "-b", "feature");
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(checkout), "normal checkout with a nested linked worktree");

        var outside = Path.Combine(_temp.FullName, "outside");
        await Git(_temp.FullName, "clone", "--no-checkout", "--separate-git-dir",
            Path.Combine(outside, ".metadata"), "--", source, outside);
        await Git(outside, "worktree", "add", "../outside-feature", "-b", "feature");
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(outside), "all linked worktrees are outside the folder");

        async Task<string> MakeContainer(string name, bool coreBare, string metadata = ".bare")
        {
            var root = Create(name);
            await Git(_temp.FullName, "clone", "--bare", "--", source, Path.Combine(root, metadata));
            await File.WriteAllTextAsync(Path.Combine(root, ".git"), $"gitdir: ./{metadata}\n");
            await Git(root, "worktree", "add", "develop", "develop");
            await Git(root, "config", "core.bare", coreBare ? "true" : "false");
            return root;
        }

        async Task<string> SeparateCheckout(string name)
        {
            var root = Create(name);
            await Git(root, "init", "-b", "develop", "--separate-git-dir", ".metadata", ".");
            return root;
        }
    }

    [Fact]
    public async Task MetadataPastTheFolderBoundaryOrNormalGitDirectoryIsNotAContainer()
    {
        var checkout = Create("normal");
        await Git(checkout, "init", "-b", "develop");
        await CommitFixture(checkout);
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(checkout));
        var untrusted = Create("sibling");
        await File.WriteAllTextAsync(Path.Combine(untrusted, ".git"), "gitdir: ../normal/.git\n");
        Assert.False(await LocalWorktreeContainer.IsContainerAsync(untrusted));
    }

    private string Create(string name) => _temp.CreateSubdirectory(name).FullName;

    private static async Task CommitFixture(string path)
    {
        await File.WriteAllTextAsync(Path.Combine(path, "README.md"), "fixture readme\n");
        await Git(path, "add", "--", "README.md");
        await Git(path, "commit", "-m", "fixture base");
    }

    private static async Task Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var arg in new[] { "-c", "user.email=fixture@example.invalid", "-c", "user.name=Fixture",
                     "-c", "commit.gpgSign=false", "-c", "core.hooksPath=.no-fixture-hooks" }.Concat(args))
            start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
