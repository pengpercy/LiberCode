using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class LocalWorktreeStructureSafetyTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-cleanup-structure-");
    private string Worktrees => Path.Combine(_fixture.FullName, "worktrees");

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task CleanupRejectsPopulatedSubmoduleBeforeAnyRemoval(bool automatic, bool ignoredOnly)
    {
        const string relativeModule = "vendor/module space";
        var (manager, record, source) = await CreateAsync(withModule: true);
        await Git(record.ProjectPath, "-c", "protocol.file.allow=always", "submodule", "update",
            "--init", "--", relativeModule);
        var module = Path.Combine(record.ProjectPath, relativeModule);
        var file = Path.Combine(module, ignoredOnly ? "only.local" : "visible.txt");
        const string contents = "fixture changes must stay intact";
        File.WriteAllText(file, contents);
        if (ignoredOnly)
            Assert.Empty(await Git(record.ProjectPath, "status", "--porcelain", "--ignore-submodules=none"));

        var parentBefore = await IndexBytes(record.ProjectPath);
        var childBefore = await IndexBytes(module);
        var registration = await Git(source, "worktree", "list", "--porcelain");
        int writeAttempts = 0;
        var audit = new ProjectMachine(command: async (directory, program, args, input, env, token) =>
        {
            // The guard must stop before any child probe or mutation. The
            // explicit protocol override above exists only in the fixture.
            if (directory == module || args[0] == "submodule" || args.Take(2).SequenceEqual(["worktree", "remove"]))
                writeAttempts++;
            return await ProjectMachine.Local.RunAsync(directory, program, args, token, input, env);
        });
        manager = new ManagedProjectWorktrees(Worktrees, audit);

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(record, new(), allowCustomCommand: false, CancellationToken.None, automatic));

        Assert.Contains("populated submodule", error.Message);
        Assert.Equal(0, writeAttempts);
        Assert.Equal(contents, File.ReadAllText(file));
        Assert.Equal(parentBefore, await IndexBytes(record.ProjectPath));
        Assert.Equal(childBefore, await IndexBytes(module));
        Assert.Equal(registration, await Git(source, "worktree", "list", "--porcelain"));
    }

    [Fact]
    public async Task CleanupKeepsLocalHistoryInItsDeinitializedSubmoduleMetadata()
    {
        const string relativeModule = "vendor/module space";
        var (_, record, source) = await CreateAsync(withModule: true);
        var checkout = Assert.Single(record.Checkouts);
        var manager = new WorktreeManager();
        Task<string?> Inspect() => manager.CleanupBlockerAsync(record.ProjectPath, record.Branch,
            checkout.BaseCommit, null, [], CancellationToken.None, protectHiddenLocalFiles: true);

        // An initialized module in the source checkout must not block an
        // unrelated linked worktree whose module has never been initialized.
        Assert.Null(await Inspect());
        await Git(record.ProjectPath, "-c", "protocol.file.allow=always", "submodule", "update",
            "--init", "--", relativeModule);
        var module = Path.Combine(record.ProjectPath, relativeModule);
        var childAdmin = await Git(module, "rev-parse", "--absolute-git-dir");
        var original = await Git(module, "rev-parse", "HEAD");
        await Git(module, "checkout", "-qb", "local-only");
        await Git(module, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={Path.Combine(_fixture.FullName, ".no-hooks")}",
            "commit", "--allow-empty", "-qm", "keep this local child commit");
        var unpublished = await Git(module, "rev-parse", "HEAD");
        await Git(module, "checkout", "--detach", original);
        await Git(record.ProjectPath, "submodule", "deinit", "--", relativeModule);
        Assert.Empty(await Git(record.ProjectPath, "status", "--porcelain", "--ignore-submodules=none"));
        Assert.False(Directory.Exists(module) && Directory.EnumerateFileSystemEntries(module).Any());
        var indexBefore = await IndexBytes(record.ProjectPath);
        var registrations = await Git(source, "worktree", "list", "--porcelain");

        var blocker = await Inspect();
        Assert.True(blocker?.Contains("deinitialized submodule history", StringComparison.Ordinal) == true,
            "Cleanup must preserve retained history after a local submodule is deinitialized.");
        Assert.Equal(unpublished, await Git(record.ProjectPath, "--git-dir=" + childAdmin, "rev-parse", "refs/heads/local-only"));
        Assert.Equal(indexBefore, await IndexBytes(record.ProjectPath));
        Assert.Equal(registrations, await Git(source, "worktree", "list", "--porcelain"));
    }

    [Fact]
    public async Task CleanupChecksActualSparsePatternsWithoutMaterializingExcludedGitlinkOrFiles()
    {
        var (manager, record, source) = await CreateAsync(withModule: true);
        await Git(record.ProjectPath, "sparse-checkout", "set", "--no-cone", "/visible.txt");
        var module = Path.Combine(record.ProjectPath, "vendor/module space");
        var excluded = Path.Combine(record.ProjectPath, "not in spec.txt");
        Assert.False(Directory.Exists(module));
        Assert.False(File.Exists(excluded));
        var before = await IndexBytes(record.ProjectPath);
        var checkouts = Assert.Single(record.Checkouts);
        var verification = await new WorktreeManager().CleanupBlockerAsync(record.ProjectPath, record.Branch,
            checkouts.BaseCommit, null, [], CancellationToken.None, protectHiddenLocalFiles: true);
        Assert.Equal(before, await IndexBytes(record.ProjectPath));
        Assert.False(Directory.Exists(module));
        Assert.False(File.Exists(excluded));

        var probe = await ProjectMachine.Local.RunAsync(record.ProjectPath, "git",
            ["sparse-checkout", "check-rules", "-z"], CancellationToken.None, "not in spec.txt\0");
        if (probe.ExitCode != 0)
        {
            Assert.Contains("Could not verify sparse checkout rules", verification);
            return; // Old CLI cannot establish sparsity safely; no removal attempted.
        }
        Assert.Null(verification);
        await manager.RemoveAsync(record, new(), allowCustomCommand: false, CancellationToken.None, automatic: true);
        Assert.False(Directory.Exists(record.Root));
        Assert.True(File.Exists(Path.Combine(source, "not in spec.txt")));
        Assert.True(Directory.Exists(Path.Combine(source, "vendor/module space")));
    }

    [Fact]
    public async Task SparseModeDoesNotLicenseAbsentTrackedPathsManuallyHiddenInsideItsRules()
    {
        var (manager, record, source) = await CreateAsync(withModule: false);
        const string selected = "visible.txt";
        await Git(record.ProjectPath, "sparse-checkout", "set", "--no-cone", $"/{selected}");
        var missing = Path.Combine(record.ProjectPath, selected);
        await Git(record.ProjectPath, "update-index", "--skip-worktree", "--", selected);
        File.Delete(missing);
        Assert.Empty(await Git(record.ProjectPath, "status", "--porcelain"));
        Assert.Contains($"S {selected}", await Git(record.ProjectPath, "ls-files", "-v"));
        var index = await IndexBytes(record.ProjectPath);
        var registration = await Git(source, "worktree", "list", "--porcelain");

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(record, new(), allowCustomCommand: false, CancellationToken.None, automatic: true));

        Assert.True(error.Message.Contains("hidden from Git status", StringComparison.Ordinal) ||
            error.Message.Contains("Could not verify sparse checkout rules", StringComparison.Ordinal));
        Assert.False(File.Exists(missing));
        Assert.False(File.Exists(Path.Combine(record.ProjectPath, "not in spec.txt")));
        Assert.Equal(index, await IndexBytes(record.ProjectPath));
        Assert.Equal(registration, await Git(source, "worktree", "list", "--porcelain"));
    }

    private async Task<(ManagedProjectWorktrees Manager, ManagedProjectWorktree Record, string Source)> CreateAsync(bool withModule)
    {
        var source = _fixture.CreateSubdirectory("parent").FullName;
        await SeedRepository(source);
        if (withModule)
        {
            // Every clone/remote value is an isolated local temp directory.
            var child = _fixture.CreateSubdirectory("child").FullName;
            await SeedRepository(child);
            await Git(source, "-c", "protocol.file.allow=always", "submodule", "add",
                "--", child, "vendor/module space");
            await Git(source, "commit", "-m", "add fixture module");
        }
        var manager = new ManagedProjectWorktrees(Worktrees);
        var file = new ProjectFile(null, null, "none", null, null, null);
        var record = await manager.CreateAsync(source, new(), file, "fixture", "main", CancellationToken.None);
        return (manager, record, source);
    }

    private static async Task SeedRepository(string root)
    {
        await Git(root, "init", "-b", "main");
        await Git(root, "config", "user.name", "Fixture");
        await Git(root, "config", "user.email", "fixture@example.invalid");
        await Git(root, "config", "commit.gpgsign", "false");
        await Git(root, "config", "core.hooksPath", Path.Combine(root, ".no-hooks"));
        File.WriteAllText(Path.Combine(root, ".gitignore"), "*.local\n");
        File.WriteAllText(Path.Combine(root, "visible.txt"), "included\n");
        File.WriteAllText(Path.Combine(root, "not in spec.txt"), "excluded\n");
        await Git(root, "add", "--", ".");
        await Git(root, "commit", "-m", "fixture base");
    }

    private static async Task<byte[]> IndexBytes(string checkout)
    {
        var index = await Git(checkout, "rev-parse", "--git-path", "index");
        return await File.ReadAllBytesAsync(Path.GetFullPath(index, checkout));
    }

    private static async Task<string> Git(string checkout, params string[] arguments)
    {
        var result = await ProjectMachine.Local.RunAsync(checkout, "git", arguments, CancellationToken.None,
            environment: new Dictionary<string, string> { ["GIT_OPTIONAL_LOCKS"] = "0" });
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.Trim();
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
