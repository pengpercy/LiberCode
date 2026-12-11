using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class WorktreeRepositorySelectionTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-selection-");

    [Fact]
    public async Task MissingExplicitRepositoryNeverFallsBackToProjectGitRoot()
    {
        var project = await InitAsync("project", "root");
        var selected = await InitAsync("project/selected", "secondary");
        Directory.Move(selected, Path.Combine(project, "moved"));
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(selected, "Selected")] };
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-missing", "main", default, _ => called = true,
            Selected(selected)));

        Assert.Contains("no longer available", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-missing"));
    }

    [Fact]
    public async Task MarkerDirectoryCannotStandInForAnIndependentGitRoot()
    {
        var project = await InitAsync("project", "root");
        var selected = _temp.CreateSubdirectory("project/selected").FullName;
        Directory.CreateDirectory(Path.Combine(selected, ".git"));
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(selected, "Selected")] };
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-marker", "main", default, _ => called = true,
            Selected(selected)));

        Assert.Contains("no longer an independent Git checkout", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-marker"));
    }

    [Fact]
    public async Task PrimaryAndItsLinkedCheckoutCannotClaimSameWorkspaceBranch()
    {
        var project = await InitAsync("project", "root");
        var linked = Path.Combine(_temp.FullName, "linked");
        await Git(project, "worktree", "add", "-b", "linked-fixture", linked);
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(linked, "Linked checkout")] };
        var baselines = await Git(project, "worktree", "list", "--porcelain");
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-shared", null, default, _ => called = true, Selected(linked)));

        Assert.Contains("share one Git repository", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal(baselines, await Git(project, "worktree", "list", "--porcelain"));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-shared"));
    }

    [Fact]
    public async Task ExplicitDistinctTargetsUseTheirOwnGitRootsWithoutIncludingOtherDiscoveredRepo()
    {
        var project = await InitAsync("project", "root");
        var selected = await InitAsync("project/selected", "secondary");
        var excluded = await InitAsync("project/excluded", "not selected");
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var workspace = await new ManagedProjectWorktrees(storage).CreateAsync(
            project, new(), null, "fixture-distinct", "main", default, selectedRepositories: Selected(selected));

        Assert.Equal(new[] { project, selected }, workspace.Checkouts.Select(item => item.Source));
        Assert.Equal("root", await File.ReadAllTextAsync(Path.Combine(workspace.Checkouts[0].Path, "content.txt")));
        Assert.Equal("secondary", await File.ReadAllTextAsync(Path.Combine(workspace.Checkouts[1].Path, "content.txt")));
        Assert.False(Directory.Exists(Path.Combine(workspace.ProjectPath, "excluded")));
        Assert.Equal("", await Git(excluded, "branch", "--list", "fixture-distinct"));
    }

    [Fact]
    public async Task MultiRepositoryWorktreeKeepsLocalDefaultCommitsAndAnExplicitBaseWins()
    {
        var api = await InitAsync("shop/api", "api main");
        var web = await InitAsync("shop/web", "web trunk initial");
        var shop = Path.GetDirectoryName(api)!;
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(api, "API"), new(web, "Web")] };
        var manager = new ManagedProjectWorktrees(storage);
        await Git(api, "switch", "-c", "release");
        await File.WriteAllTextAsync(Path.Combine(api, "content.txt"), "api release");
        await Git(api, "commit", "-qam", "release");
        var release = await Git(api, "rev-parse", "HEAD");
        await Git(api, "switch", "main");
        await Git(web, "branch", "-m", "trunk");
        var tracking = await Git(web, "rev-parse", "HEAD");
        await Git(web, "update-ref", "refs/remotes/origin/trunk", tracking);
        await Git(web, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/trunk");
        await File.WriteAllTextAsync(Path.Combine(web, "content.txt"), "must keep the unpushed local commit");
        await Git(web, "commit", "-qam", "local trunk work");
        var local = await Git(web, "rev-parse", "HEAD");
        await Git(web, "switch", "-c", "unrelated-topic");
        await Git(web, "commit", "--allow-empty", "-qm", "not the default branch");
        var topic = await Git(web, "rev-parse", "HEAD");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var mixed = await manager.CreateAsync(shop, settings, null, "fixture-workspace-release", "release", timeout.Token);
        Assert.Equal(release, await CheckoutTip(mixed, api));
        Assert.True(local == await CheckoutTip(mixed, web),
            "A missing explicit base in a secondary repository falls back to its current local default branch, not a stale origin tracking snapshot.");
        var normal = await manager.CreateAsync(shop, settings, null, "fixture-workspace-default", null, timeout.Token);
        Assert.Equal(local, await CheckoutTip(normal, web));
        Assert.Equal("must keep the unpushed local commit",
            await File.ReadAllTextAsync(Path.Combine(Assert.Single(normal.Checkouts, c => c.Source == web).Path, "content.txt")));

        var selected = await manager.CreateAsync(shop, settings, null, "fixture-workspace-picked", "release", timeout.Token,
            selectedRepositories: Selected(api));
        Assert.Equal(release, await CheckoutTip(selected, api));
        Assert.DoesNotContain(selected.Checkouts, checkout => checkout.Source == web);
        var explicitTracking = await manager.CreateAsync(shop, settings, null, "fixture-workspace-explicit-tracking",
            "refs/remotes/origin/trunk", timeout.Token, selectedRepositories: Selected(web));
        Assert.Equal(tracking, await CheckoutTip(explicitTracking, web));
        var explicitHead = await manager.CreateAsync(shop, settings, null, "fixture-workspace-explicit-head",
            "HEAD", timeout.Token, selectedRepositories: Selected(web));
        Assert.Equal(topic, await CheckoutTip(explicitHead, web));
        Assert.Equal(topic, await Git(web, "rev-parse", "HEAD"));
        Assert.Equal(tracking, await Git(web, "rev-parse", "refs/remotes/origin/trunk"));

        // Keep both a local default-lookalike and a dangling origin/HEAD. In
        // the absence of a usable declaration, neither is the current branch.
        await Git(web, "branch", "main", tracking);
        await Git(web, "update-ref", "-d", "refs/remotes/origin/trunk");
        Assert.Equal("refs/remotes/origin/trunk", await Git(web, "symbolic-ref", "refs/remotes/origin/HEAD"));
        Assert.Equal("", await Git(web, "for-each-ref", "--format=%(refname)", "refs/remotes/origin/trunk"));
        var danglingDefault = await manager.CreateAsync(shop, settings, null, "fixture-workspace-dangling-default",
            null, timeout.Token, selectedRepositories: Selected(web));
        Assert.True(topic == await CheckoutTip(danglingDefault, web),
            "Without a usable origin default ref, start from the actual local checkout rather than a guessed main branch.");
        var unchangedExplicit = await manager.CreateAsync(shop, settings, null, "fixture-workspace-explicit-local",
            "refs/heads/trunk", timeout.Token, selectedRepositories: Selected(web));
        Assert.Equal(local, await CheckoutTip(unchangedExplicit, web));
        Assert.Equal(topic, await Git(web, "rev-parse", "HEAD"));
        Assert.Equal(tracking, await Git(web, "rev-parse", "refs/heads/main"));
        Assert.False(File.Exists(Path.Combine(web, ".git", "FETCH_HEAD")));

        static async Task<string> CheckoutTip(ManagedProjectWorktree workspace, string source)
        {
            var checkout = Assert.Single(workspace.Checkouts, item => item.Source == source);
            var actual = await Git(checkout.Path, "rev-parse", "HEAD");
            Assert.Equal(checkout.BaseCommit, actual);
            return actual;
        }
    }

    [Fact]
    public async Task AutomaticSelectionRejectsTwoCheckoutsOfTheSameRepositoryBeforePlanning()
    {
        var project = await InitAsync("project", "root");
        var sibling = Path.Combine(_temp.FullName, "sibling");
        await Git(project, "worktree", "add", "-b", "linked-fixture", sibling);
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var manager = new ManagedProjectWorktrees(storage);
        var error = await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(project,
            new() { Folders = [new(sibling, "Sibling")] }, null, "fixture-duplicate", null, default));
        Assert.Contains("share one Git repository", error.Message);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-duplicate"));
    }

    [Fact]
    public async Task NestedInitializedSubmoduleCannotAlsoBeMaterializedAsAnIndependentCheckout()
    {
        var project = await InitAsync("project", "root");
        var moduleSource = await InitAsync("fixture-module", "module");
        const string relative = "vendor/module fixture";
        await Git(project, "-c", "protocol.file.allow=always", "submodule", "add", "--", moduleSource, relative);
        await Git(project, "commit", "-m", "fixture gitlink");
        var module = Path.GetFullPath(relative, project);
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, new() { Folders = [new(module, "Module")] }, null, "fixture-nested-conflict", "main", default,
            selectedRepositories: Selected(module)));
        Assert.Contains("overlaps tracked data or a submodule", error.Message);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-nested-conflict"));
        Assert.Equal("module", await File.ReadAllTextAsync(Path.Combine(module, "content.txt")));
    }

    [Fact]
    public async Task ExplicitCleanupProtectsIgnoredLocalDataJustLikeAutomaticCleanup()
    {
        var project = await InitAsync("project", "root");
        await File.WriteAllTextAsync(Path.Combine(project, ".gitignore"), "*.local\n");
        await Git(project, "add", "--", ".gitignore");
        await Git(project, "commit", "-m", "fixture ignore");
        var manager = new ManagedProjectWorktrees(Path.Combine(_temp.FullName, "worktrees"));
        var record = await manager.CreateAsync(project, new(), null, "fixture-manual-remove", null, default);
        var ignoredFile = Path.Combine(record.ProjectPath, "only-copy.local");
        await File.WriteAllTextAsync(ignoredFile, "manual remove may not discard local data");

        var error = await Assert.ThrowsAsync<IOException>(() =>
            manager.RemoveAsync(record, new(), allowCustomCommand: false, default));
        Assert.Contains("ignored local files", error.Message);
        Assert.Equal("manual remove may not discard local data", await File.ReadAllTextAsync(ignoredFile));
        Assert.True(await manager.IsPresentAsync(record, default));
    }

    [Fact]
    public async Task RestoreRejectsAnOccupiedSecondRepositoryBeforeRecreatingTheFirst()
    {
        var project = await InitAsync("project", "first");
        var secondary = await InitAsync("secondary", "second");
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var manager = new ManagedProjectWorktrees(storage);
        var settings = new ProjectConfiguration { Folders = [new(secondary, "Secondary")] };
        var record = await manager.CreateAsync(project, settings, null, "fixture-restore-occupied", null, default);
        var first = Assert.Single(record.Checkouts, item => item.Source == project);
        var second = Assert.Single(record.Checkouts, item => item.Source == secondary);
        foreach (var item in record.Checkouts)
            await Git(item.Source, "worktree", "remove", "--", item.Path);
        var unrelated = Directory.CreateDirectory(second.Path);
        var localFile = Path.Combine(unrelated.FullName, "only-copy.txt");
        await File.WriteAllTextAsync(localFile, "do not overwrite");

        await Assert.ThrowsAsync<IOException>(() => manager.RestoreAsync(record, settings, default));
        Assert.False(Directory.Exists(first.Path));
        Assert.Equal("do not overwrite", await File.ReadAllTextAsync(localFile));
        Assert.NotEqual("", await Git(project, "branch", "--list", record.Branch));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSecondRepositoryRollsBackOnlyUnchangedOwnedWorktree(bool injectLocalData)
    {
        var project = await InitAsync("project", "first");
        var secondary = await InitAsync("secondary-longer", "second");
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(secondary, "Secondary")] };
        await File.WriteAllTextAsync(Path.Combine(project, ".gitignore"), "*.local\n");
        await Git(project, "add", "--", ".gitignore");
        await Git(project, "commit", "-m", "fixture ignore");
        ManagedProjectWorktree? planned = null;
        var audit = new ProjectMachine(command: async (directory, executable, arguments, input, environment, ct) =>
        {
            if (directory == secondary && arguments.Take(2).SequenceEqual(["worktree", "add"]))
            {
                if (injectLocalData)
                {
                    var firstCheckout = Assert.Single(planned!.Checkouts, row => row.Source == project);
                    await File.WriteAllTextAsync(Path.Combine(firstCheckout.Path, "only-copy.local"), "do not discard", ct);
                }
                return (1, "", "fixture secondary creation failure");
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, arguments, ct, input, environment);
        });
        var manager = new ManagedProjectWorktrees(storage, audit);

        var error = await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(project, settings, null,
            "fixture-failed-second", null, default, record => planned = record));
        Assert.Contains("fixture secondary creation failure", error.Message);
        var first = Assert.Single(planned!.Checkouts, row => row.Source == project);
        if (injectLocalData)
        {
            Assert.Equal("do not discard", await File.ReadAllTextAsync(Path.Combine(first.Path, "only-copy.local")));
            Assert.NotEqual("", await Git(project, "branch", "--list", planned.Branch));
        }
        else
        {
            Assert.False(Directory.Exists(first.Path));
            Assert.Equal("", await Git(project, "branch", "--list", planned.Branch));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EligibilityUsesMachinePathComparerNotCallerComparer(bool caseSensitive)
    {
        var comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        Assert.Equal(caseSensitive, WorktreeRepositorySelection.HasMissingRepository(["/work/Repo"],
            ["/work/repo"], comparer));
        Assert.False(WorktreeRepositorySelection.HasMissingRepository([], [], comparer));
    }

    private static HashSet<string> Selected(string path) => new(ProjectMachine.Local.PathComparer) { path };

    private async Task<string> InitAsync(string path, string content)
    {
        var folder = _temp.CreateSubdirectory(path).FullName;
        await Git(folder, "init", "-b", "main");
        await Git(folder, "config", "user.name", "Fixture");
        await Git(folder, "config", "user.email", "fixture@example.invalid");
        await Git(folder, "config", "commit.gpgsign", "false");
        await Git(folder, "config", "core.hooksPath", Path.Combine(folder, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(folder, "content.txt"), content);
        await Git(folder, "add", "content.txt");
        await Git(folder, "commit", "-m", "fixture");
        return folder;
    }

    private static async Task<string> Git(string directory, params string[] args)
    {
        var result = await ProjectMachine.Local.RunAsync(directory, "git", args, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.Trim();
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
