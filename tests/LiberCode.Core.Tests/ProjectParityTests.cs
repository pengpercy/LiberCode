using LiberCode.Core.Integrations;
using System.Diagnostics;
using System.Text.Json;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

[CollectionDefinition("Managed worktree integration", DisableParallelization = true)]
public sealed class ManagedWorktreeIntegrationTests;

[Collection("Managed worktree integration")]
public sealed class ProjectParityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("libercode-project-parity-").FullName;

    [Fact]
    public async Task MultipleRepositoriesAreIsolatedRecoveredAndProtectedFromCleanup()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
        var docs = Path.Combine(project, "docs");
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(docs);
            File.WriteAllText(Path.Combine(docs, "reference.txt"), "shared");
        }
        var nested = await RepositoryAsync(Path.Combine(project, "packages", "nested"));
        var external = await RepositoryAsync(Path.Combine(_root, "external repo"));
        var config = new ProjectConfiguration { Folders = [new(external, "External")] };
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "worktrees"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var created = await manager.CreateAsync(project, config, null, "fixture-parity", "fixture-base", timeout.Token);
        Assert.Equal(2, created.Checkouts.Length);
        if (!OperatingSystem.IsWindows())
            Assert.True(File.Exists(Path.Combine(created.ProjectPath, "docs", "reference.txt")));
        Assert.All(created.Checkouts, checkout => Assert.True(File.Exists(Path.Combine(checkout.Path, "tracked.txt"))));
        Assert.Contains(created.Checkouts, checkout => checkout.Path == Path.Combine(created.ProjectPath, "packages", "nested"));
        var externalPath = created.Checkouts.Single(checkout => checkout.Source == external).Path;
        Assert.False(ProjectWorkspace.ContainsFolder(created.ProjectPath, externalPath));
        var files = await ProjectWorkspace.ListManagedFilesAsync(created, timeout.Token);
        Assert.Contains(Path.Combine(externalPath, "tracked.txt"), files);
        Assert.Contains(Path.Combine(created.ProjectPath, "packages", "nested", "tracked.txt"), files);
        var actualBranch = await new GitWorkspaceService().GetCurrentBranchAsync(externalPath, timeout.Token);
        Assert.Equal("fixture-parity", actualBranch);

        var database = Path.Combine(_root, "workspace.sqlite");
        using (var store = new SqliteOrchestrationEngine(database)) store.WriteManagedWorktree("project", created);
        using var reopened = new SqliteOrchestrationEngine(database);
        var workspace = Assert.Single(reopened.ListManagedWorktrees("project"));
        var novel = Path.Combine(externalPath, "untracked.txt");
        File.WriteAllText(novel, "keep this local file");
        await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(workspace, config, true, timeout.Token));
        Assert.True(File.Exists(novel));
        Assert.True(Directory.Exists(workspace.Checkouts.Single(item => item.Source == nested).Path));

        File.Delete(novel);
        File.WriteAllText(Path.Combine(externalPath, "tracked.txt"), "new commit");
        await GitAsync(externalPath, "commit", "-qam", "local change");
        await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(workspace, config, true, timeout.Token));
        Assert.False(await manager.MeetsGitCleanupRuleAsync(workspace, false, true, timeout.Token));
        await GitAsync(external, "merge", "--ff-only", "fixture-parity");
        Assert.True(await manager.MeetsGitCleanupRuleAsync(workspace, false, true, timeout.Token));

        await manager.RemoveAsync(workspace, config, true, timeout.Token);
        Assert.False(Directory.Exists(workspace.Root));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.Exists(Path.Combine(project, "docs", "reference.txt")));
        Assert.True(File.Exists(Path.Combine(nested, "tracked.txt")));
        await manager.RestoreAsync(workspace, config, timeout.Token);
        Assert.True(File.Exists(Path.Combine(externalPath, "tracked.txt")));
        Assert.Equal(workspace.Branch, await new GitWorkspaceService().GetCurrentBranchAsync(externalPath, timeout.Token));
        Directory.Delete(externalPath, recursive: true);
        await manager.RestoreAsync(workspace, config, timeout.Token);
        Assert.True(File.Exists(Path.Combine(externalPath, "tracked.txt")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RefusesUntrackedWorktreeProjectsBeforeGitAdd(bool managed, bool aliased)
    {
        if (aliased && OperatingSystem.IsWindows()) return;
        var repository = await RepositoryAsync(Path.Combine(_root, "repository"));
        var nested = Directory.CreateDirectory(Path.Combine(repository, "local folder")).FullName;
        File.WriteAllText(Path.Combine(nested, "local.txt"), "untracked");
        var source = aliased ? Path.Combine(_root, "project alias") : nested;
        if (aliased) Directory.CreateSymbolicLink(source, nested);
        var storage = Path.Combine(_root, "worktrees");
        var addAttempts = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable == "git" && args.Take(2).SequenceEqual(new[] { "worktree", "add" }))
                Interlocked.Increment(ref addAttempts);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        const string branch = "fixture-untracked-project";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var manager = new WorktreeManager(machine);
        var managedWorktrees = new ManagedProjectWorktrees(storage, machine);
        var planned = false;
        string error;
        if (managed)
        {
            error = (await Assert.ThrowsAsync<IOException>(() => managedWorktrees.CreateAsync(source,
                new(), null, branch, null, timeout.Token, _ => planned = true))).Message;
        }
        else
        {
            var result = await manager.CreateWorktreeAsync(source, branch, worktreesRoot: storage, ct: timeout.Token);
            Assert.False(result.Success);
            error = result.ErrorMessage ?? "";
        }
        Assert.True(addAttempts == 0 && !planned,
            "An untracked project directory is rejected before worktree add or persistence.");
        Assert.Contains(source, error);
        Assert.Contains(repository, error);
        Assert.False(Directory.Exists(storage));
        Assert.Null(await manager.ResolveCommitAsync(repository, "refs/heads/" + branch, timeout.Token));

        await GitAsync(repository, "add", "--", "local folder/local.txt");
        await GitAsync(repository, "commit", "-qm", "track package");
        if (managed)
        {
            var created = await managedWorktrees.CreateAsync(nested, new(), null, branch, null, timeout.Token);
            Assert.True(File.Exists(Path.Combine(created.ProjectPath, "local.txt")));
            await managedWorktrees.RemoveAsync(created, new(), true, timeout.Token);
        }
        else
        {
            var created = await manager.CreateWorktreeAsync(source, branch, worktreesRoot: storage, ct: timeout.Token);
            Assert.True(created.Success, created.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(created.WorktreePath, "local.txt")));
        }
        Assert.Equal(1, addAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingWorktreeBaseDoesNotExposePrivateRefsOrLeaveAWorkspace(bool managed)
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "checkout"));
        var storage = Path.Combine(_root, "worktrees");
        var worktrees = new WorktreeManager();
        var manager = new ManagedProjectWorktrees(storage);
        const string requestedBase = "fixture/previous-base";
        const string branch = "fixture-recoverable";
        const string expected = "The worktree base is unavailable. Choose an existing branch, tag, or commit and try again.";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var planned = false;
        string error;
        if (managed)
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(repository, new(), null, branch,
                requestedBase, timeout.Token, _ => planned = true));
            error = failure.Message;
        }
        else
        {
            var failure = await worktrees.CreateWorktreeAsync(repository, branch, requestedBase, storage, timeout.Token);
            Assert.False(failure.Success);
            error = failure.ErrorMessage ?? "";
        }

        Assert.True(error == expected && !planned && !Directory.Exists(storage),
            "An unresolved worktree base reports a private-safe recovery message before creating storage.");
        Assert.DoesNotContain(requestedBase, error);
        Assert.DoesNotContain(repository, error);
        Assert.Null(await worktrees.ResolveCommitAsync(repository, "refs/heads/" + branch, timeout.Token));

        if (managed)
        {
            var retried = await manager.CreateAsync(repository, new(), null, branch, "main", timeout.Token);
            Assert.True(File.Exists(Path.Combine(retried.ProjectPath, "tracked.txt")));
        }
        else
        {
            var retried = await worktrees.CreateWorktreeAsync(repository, branch, "main", storage, timeout.Token);
            Assert.True(retried.Success, retried.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(retried.WorktreePath, "tracked.txt")));
        }
    }

    [Fact]
    public async Task FailedBranchSwitchPreservesStateAndDoesNotRetainRawGitDiagnostics()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "fixture-private-checkout"));
        const string missing = "private-fixture-branch";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var head = await ProjectMachine.Local.RunAsync(repository, "git", ["rev-parse", "HEAD"], timeout.Token);
        Assert.Equal(0, head.ExitCode);
        var edited = Path.Combine(repository, "tracked.txt");
        await File.WriteAllTextAsync(edited, "local edit");
        var git = new GitWorkspaceService();
        var refused = await git.SwitchBranchWhenIdleAsync(repository, missing, () => [], () => true, timeout.Token);
        Assert.False(refused.Switched);
        Assert.Equal(head, await ProjectMachine.Local.RunAsync(repository, "git", ["rev-parse", "HEAD"], timeout.Token));
        Assert.Equal("main", await git.GetCurrentBranchAsync(repository, timeout.Token));
        Assert.Equal("local edit", await File.ReadAllTextAsync(edited));
        Assert.True(string.IsNullOrEmpty(refused.Error),
            "The rejected switch must not return Git command arguments or raw diagnostics to the application.");
        Assert.DoesNotContain(missing, refused.ToString());
        Assert.DoesNotContain(repository, refused.ToString());
        Assert.True(refused.GetType().GetProperty("ExitCode")?.GetValue(refused) is int exitCode && exitCode != 0);
        Assert.True(refused.GetType().GetProperty("StandardErrorByteLength")?.GetValue(refused) is int size && size > 0);
    }

    [Fact]
    public async Task BranchSwitchPreservesAnIgnoredLocalFileTrackedByTheTarget()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "ignored-file-checkout"));
        const string file = "local.settings";
        const string target = "track-settings";
        var localFile = Path.Combine(repository, file);
        await File.WriteAllTextAsync(Path.Combine(repository, ".gitignore"), file + "\n");
        await GitAsync(repository, "add", ".gitignore");
        await GitAsync(repository, "commit", "-qm", "ignore developer-local settings");
        await GitAsync(repository, "switch", "-c", target);
        await File.WriteAllTextAsync(localFile, "branch default\n");
        await GitAsync(repository, "add", "-f", "--", file);
        await GitAsync(repository, "commit", "-qm", "add shared branch settings");
        await GitAsync(repository, "switch", "main");
        await File.WriteAllTextAsync(localFile, "local settings to preserve\n");
        await GitAsync(repository, "check-ignore", "--", file);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var git = new GitWorkspaceService();
        var refused = await git.SwitchBranchWhenIdleAsync(repository, target, () => [], () => true, timeout.Token);
        Assert.True(!refused.Switched && refused.LocalChangesWouldBeOverwritten,
            "Switching branches must not silently overwrite ignored developer-local files.");
        Assert.True(refused.GetType().GetProperty("UntrackedFilesWouldBeOverwritten")?.GetValue(refused) is true);
        Assert.Equal("main", await git.GetCurrentBranchAsync(repository, timeout.Token));
        Assert.Equal("local settings to preserve\n", await File.ReadAllTextAsync(localFile, timeout.Token));
        Assert.DoesNotContain(file, refused.ToString(), StringComparison.Ordinal);
        var saved = Path.Combine(_root, "saved settings");
        File.Move(localFile, saved);
        Assert.True((await git.SwitchBranchWhenIdleAsync(repository, target, () => [], () => true, timeout.Token)).Switched);
        Assert.Equal(target, await git.GetCurrentBranchAsync(repository, timeout.Token));
        Assert.Equal("branch default\n", await File.ReadAllTextAsync(localFile, timeout.Token));
        Assert.Equal("local settings to preserve\n", await File.ReadAllTextAsync(saved, timeout.Token));
    }

    [Fact]
    public async Task MissingBranchNeverChecksOutADirtyFileOfTheSameName()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "checkout"));
        const string name = "obsolete-branch";
        var path = Path.Combine(repository, name);
        await File.WriteAllTextAsync(path, "committed content");
        await GitAsync(repository, "add", "--", name);
        await GitAsync(repository, "commit", "-qm", "add colliding filename");
        await GitAsync(repository, "branch", name);
        await GitAsync(repository, "branch", "-d", name);
        await File.WriteAllTextAsync(path, "uncommitted work");

        var git = new GitWorkspaceService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var refused = await git.SwitchBranchWhenIdleAsync(repository, name, () => [], () => true, timeout.Token);
        Assert.True(!refused.Switched && await File.ReadAllTextAsync(path) == "uncommitted work",
            "An obsolete branch cannot silently restore a same-named file.");
        Assert.Equal("main", await git.GetCurrentBranchAsync(repository, timeout.Token));

        await GitAsync(repository, "branch", name);
        var switched = await git.SwitchBranchWhenIdleAsync(repository, name, () => [], () => true, timeout.Token);
        Assert.True(switched.Switched, switched.Error);
        Assert.Equal(name, await git.GetCurrentBranchAsync(repository, timeout.Token));
        Assert.Equal("uncommitted work", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task CurrentWorktreesOmitStaleAndBareRegistrationsWithoutPruningThem()
    {
        var seed = await RepositoryAsync(Path.Combine(_root, "seed"));
        var repository = Path.Combine(_root, "bare.git");
        await GitAsync(_root, "clone", "--bare", "--quiet", seed, repository);
        var current = Path.Combine(_root, "real checkout");
        var detached = Path.Combine(_root, "detached checkout");
        var missing = Path.Combine(_root, "missing checkout");
        var replaced = Path.Combine(_root, "replaced checkout");
        var copied = Path.Combine(_root, "copied entry");
        await GitAsync(repository, "worktree", "add", current, "main");
        await GitAsync(repository, "worktree", "add", "--detach", detached, "main");
        await GitAsync(repository, "worktree", "lock", detached);
        await GitAsync(repository, "worktree", "add", "-b", "missing", missing, "main");
        await GitAsync(repository, "worktree", "add", "-b", "replaced", replaced, "main");
        await GitAsync(repository, "worktree", "lock", replaced);
        await GitAsync(repository, "worktree", "add", "-b", "copied", copied, "main");
        var realGitPointer = await File.ReadAllTextAsync(Path.Combine(current, ".git"));
        await File.WriteAllTextAsync(Path.Combine(copied, ".git"), realGitPointer);
        Directory.Delete(missing, recursive: true);
        Directory.Delete(replaced, recursive: true);
        await RepositoryAsync(replaced);
        var subdirectory = Directory.CreateDirectory(Path.Combine(current, "query subdirectory")).FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var service = new GitWorkspaceService();
        var originalRegistry = await service.ListWorktreesAsync(subdirectory, timeout.Token);
        Assert.Equal(6, originalRegistry.Count);
        var visible = await new WorktreeManager().ListAsync(subdirectory, timeout.Token);
        Assert.True(visible.Count == 2,
            "Visible checkouts exclude the bare repository and stale registrations even when the old path exists.");
        Assert.Equal("main", visible.Single(entry => entry.Path == current).Branch);
        Assert.Null(visible.Single(entry => entry.Path == detached).Branch);
        var settings = await new WorktreeManager().ListForSettingsAsync(subdirectory, timeout.Token);
        Assert.Equal(visible, settings.Where(entry => entry.Path.Length != 0));
        if (OperatingSystem.IsLinux())
            Assert.Equal("missing", Assert.Single(settings, entry => entry.Path.Length == 0).Branch);
        Assert.Equal(originalRegistry, await service.ListWorktreesAsync(subdirectory, timeout.Token));
        Assert.Equal(realGitPointer, await File.ReadAllTextAsync(Path.Combine(copied, ".git")));
        Assert.True(File.Exists(Path.Combine(replaced, "tracked.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LegacyWorktreeListRetriesOnlyAnUnsupportedNullOption(bool unsupported)
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "legacy repo"));
        var linked = Path.Combine(_root, "中文 linked checkout");
        await GitAsync(repository, "worktree", "add", "-b", "feature/old-git", linked, "main");
        if (!OperatingSystem.IsWindows())
            await GitAsync(repository, "worktree", "add", "-b", "ambiguous-lines",
                Path.Combine(_root, "unusual\nname"), "main");
        var legacyCalls = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (args.Contains("worktree") && args.Contains("list"))
            {
                if (args.Contains("-z"))
                    return unsupported ? (129, "", "error: unknown switch `z'\n") :
                        (128, "", "fatal: not a git repository\n");
                Interlocked.Increment(ref legacyCalls);
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var visible = await new WorktreeManager(machine).ListAsync(repository, timeout.Token);
        Assert.True(legacyCalls == (unsupported ? 1 : 0),
            "Only an unsupported NUL option triggers the legacy Git worktree-list attempt.");
        if (unsupported)
        {
            Assert.Equal(2, visible.Count);
            Assert.Contains(visible, entry => entry.Branch == "feature/old-git" &&
                machine.SamePath(linked, entry.Path));
            Assert.Contains(visible, entry => entry.Branch == "main" &&
                machine.SamePath(repository, entry.Path));
        }
        else Assert.Empty(visible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyWorktreeKeepsAnExplicitlyUnbornCheckout(bool hasZeroHead)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "brand new checkout")).FullName;
        await GitAsync(repo, "init", "-qb", "initial");
        var root = (await new GitWorkspaceService().GetRepositoryRootAsync(repo))!;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (args.Contains("worktree") && args.Contains("list"))
            {
                if (args.Contains("-z")) return (129, "", "error: unknown switch `z'\n");
                var head = hasZeroHead ? $"HEAD {new string('0', 40)}\n" : "";
                return (0, $"worktree {root}\n{head}branch refs/heads/initial\nunborn\n\n", "");
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var shown = await new WorktreeManager(machine).ListAsync(repo, timeout.Token);
        Assert.True(shown is [{ Branch: "initial" }] && machine.SamePath(root, shown[0].Path),
            "An explicit unborn property retains the checkout without requiring a commit.");
        Assert.Equal(hasZeroHead ? new string('0', 40) : null, shown[0].HeadSha);
        Assert.False(File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")));
    }

    [Fact]
    public async Task ManagedWorktreeUsesOnlyAnUnambiguousShortBaseFromOtherRefNamespaces()
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "worktree short ref source"));
        var adds = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable == "git" && args.Take(2).SequenceEqual(new[] { "worktree", "add" }))
                Interlocked.Increment(ref adds);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "output checkouts"), machine);
        var git = new WorktreeManager(machine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var baseline = (await git.ResolveCommitAsync(repo, "HEAD", timeout.Token))!;
        await GitAsync(repo, "switch", "-c", "temporary-tip");
        await File.WriteAllTextAsync(Path.Combine(repo, "tracked.txt"), "explicit ref content");
        await GitAsync(repo, "commit", "-qam", "tip");
        var chosen = (await git.ResolveCommitAsync(repo, "HEAD", timeout.Token))!;
        await GitAsync(repo, "update-ref", "refs/remotes/team/feature/topic", chosen);
        await GitAsync(repo, "symbolic-ref", "refs/remotes/team/short-alias", "refs/remotes/team/feature/topic");
        await GitAsync(repo, "update-ref", "refs/mirror/team/mirrored", chosen);
        await GitAsync(repo, "switch", "main");
        await GitAsync(repo, "branch", "-D", "temporary-tip");

        var destinations = new[] { "feature/topic", "short-alias", "mirrored" };
        for (var i = 0; i < destinations.Length; i++)
        {
            var from = destinations[i];
            ManagedProjectWorktree? created = null;
            var error = await Record.ExceptionAsync(async () =>
                created = await manager.CreateAsync(repo, new(), null, $"target-{i}", from, timeout.Token));
            Assert.True(error is null && created is not null,
                "An unambiguous short base name in another ref namespace can create the real checkout.");
            Assert.Equal(from, created!.BaseRef);
            Assert.Equal(chosen, await git.ResolveCommitAsync(created.ProjectPath, "HEAD", timeout.Token));
            Assert.Equal("explicit ref content", await File.ReadAllTextAsync(Path.Combine(created.ProjectPath, "tracked.txt")));
        }
        Assert.Equal(3, adds);
        await GitAsync(repo, "update-ref", "refs/remotes/other/feature/topic", baseline);
        foreach (var invalid in new[] { "feature/topic", "feature/*", "not-recorded" })
            await Assert.ThrowsAsync<IOException>(() =>
                manager.CreateAsync(repo, new(), null, "must-not-be-created", invalid, timeout.Token));
        Assert.Equal(3, adds);
        Assert.Equal(baseline, await git.ResolveCommitAsync(repo, "HEAD", timeout.Token));
        Assert.False(File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")));
    }

    [Fact]
    public async Task WorktreeBranchCollisionStopsBeforeWritingARegistrationWithSafeFeedback()
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "checkout"));
        const string conflicting = "feature/existing";
        await GitAsync(repo, "branch", conflicting);
        var storage = Path.Combine(_root, "must-not-exist-on-collision");
        var adds = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable == "git" && args.Take(2).SequenceEqual(new[] { "worktree", "add" }))
                Interlocked.Increment(ref adds);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        var manager = new WorktreeManager(machine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var before = await manager.ResolveCommitAsync(repo, "HEAD", timeout.Token);
        var denied = await manager.CreateWorktreeAsync(repo, conflicting, "main", storage, timeout.Token);
        Assert.True(!denied.Success && adds == 0 && !Directory.Exists(storage),
            "A branch name collision is detected before worktree add and workspace allocation.");
        Assert.Equal(conflicting, denied.BranchName);
        Assert.Equal(conflicting, typeof(WorktreeCreationResult).GetProperty("ConflictingBranch")?.GetValue(denied));
        Assert.Contains(conflicting, denied.ErrorMessage ?? "");
        Assert.DoesNotContain(repo, denied.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Equal(before, await manager.ResolveCommitAsync(repo, $"refs/heads/{conflicting}", timeout.Token));
        Assert.Equal(before, await manager.ResolveCommitAsync(repo, "HEAD", timeout.Token));
        Assert.Single(await new GitWorkspaceService().ListWorktreesAsync(repo, timeout.Token));

        var admitted = await manager.CreateWorktreeAsync(repo, conflicting, worktreesRoot: storage,
            ct: timeout.Token, existingBranch: true);
        Assert.True(admitted.Success, admitted.ErrorMessage);
        Assert.Equal(1, adds);
        Assert.Equal(before, await manager.ResolveCommitAsync(admitted.WorktreePath, "HEAD", timeout.Token));
    }

    [Theory]
    [InlineData("workshop", "workshop/baseline")]
    [InlineData("workshop/baseline", "workshop")]
    public async Task WorktreePrefixConflictsNameBothBranchesWithoutAllocatingCheckout(string existing, string requested)
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "private branch fixture"));
        await GitAsync(repo, "branch", existing);
        const string permitted = "workshop-baseline";
        await GitAsync(repo, "tag", "refs/heads/" + permitted);
        var storage = Path.Combine(_root, "not created for a blocked branch");
        var adds = 0;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable == "git" && args.Take(2).SequenceEqual(new[] { "worktree", "add" }))
                Interlocked.Increment(ref adds);
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        var manager = new WorktreeManager(machine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var original = await manager.ResolveCommitAsync(repo, "HEAD", timeout.Token);
        var denied = await manager.CreateWorktreeAsync(repo, requested, "main", storage, timeout.Token);
        Assert.True(!denied.Success && adds == 0 && !Directory.Exists(storage),
            "A slash-prefix branch collision is refused before worktree Git writes.");
        Assert.Equal(requested, denied.BranchName);
        Assert.Equal(existing, denied.ConflictingBranch);
        Assert.Contains($"\"{requested}\"", denied.ErrorMessage ?? "");
        Assert.Contains($"\"{existing}\"", denied.ErrorMessage ?? "");
        Assert.DoesNotContain(repo, denied.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Equal(original, await manager.ResolveCommitAsync(repo, "HEAD", timeout.Token));
        Assert.Equal(original, await manager.ResolveCommitAsync(repo, $"refs/heads/{existing}", timeout.Token));
        Assert.Single(await new GitWorkspaceService().ListWorktreesAsync(repo, timeout.Token));

        var accepted = await manager.CreateWorktreeAsync(repo, permitted, "main", storage, timeout.Token);
        Assert.True(accepted.Success && adds == 1, accepted.ErrorMessage);
        Assert.Equal(original, await manager.ResolveCommitAsync(accepted.WorktreePath, "HEAD", timeout.Token));
        Assert.Equal(original, await manager.ResolveCommitAsync(repo, "refs/tags/refs/heads/" + permitted, timeout.Token));
    }

    [Fact]
    public async Task ExistingBranchRefusalDistinguishesPrimaryAndLinkedCheckout()
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "private primary checkout"));
        await GitAsync(repo, "switch", "-c", "feature/primary");
        var linked = Path.Combine(_root, "private linked checkout");
        await GitAsync(repo, "worktree", "add", "-b", "feature/linked", linked, "main");
        await File.WriteAllTextAsync(Path.Combine(linked, "tracked.txt"), "independent uncommitted edit");
        var storage = Path.Combine(_root, "must not be allocated");
        var manager = new WorktreeManager();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var first = await manager.CreateWorktreeAsync(linked, "feature/primary", worktreesRoot: storage,
            ct: timeout.Token, existingBranch: true);
        Assert.True(!first.Success && first.ErrorMessage?.Contains("already checked out in the main repository",
            StringComparison.Ordinal) == true, "A branch in the main repository is identified even when launched from a linked checkout.");
        var second = await manager.CreateWorktreeAsync(repo, "feature/linked", worktreesRoot: storage,
            ct: timeout.Token, existingBranch: true);
        Assert.True(!second.Success && second.ErrorMessage?.Contains("already checked out in another worktree",
            StringComparison.Ordinal) == true, "An occupied linked branch gets a different safe diagnostic.");
        Assert.DoesNotContain(repo, first.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain(linked, second.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("independent uncommitted edit", await File.ReadAllTextAsync(Path.Combine(linked, "tracked.txt")));
        var service = new GitWorkspaceService();
        Assert.Equal("feature/primary", await service.GetCurrentBranchAsync(repo, timeout.Token));
        Assert.Equal("feature/linked", await service.GetCurrentBranchAsync(linked, timeout.Token));
        Assert.Equal(2, (await service.ListWorktreesAsync(repo, timeout.Token)).Count);
    }

    [Fact]
    public async Task RemovingAWorktreeChecksItsExactOwnerBeforeStartingGitRemoval()
    {
        var owner = await RepositoryAsync(Path.Combine(_root, "owner"));
        var other = await RepositoryAsync(Path.Combine(_root, "other repository"));
        var linked = Path.Combine(_root, "linked checkout");
        await GitAsync(owner, "worktree", "add", "-b", "feature/owned", linked, "main");
        var removeCalls = 0;
        var allowOwnedRemoval = false;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable == "git" && args.Take(2).SequenceEqual(new[] { "worktree", "remove" }))
            {
                Interlocked.Increment(ref removeCalls);
                if (!allowOwnedRemoval) return (128, "", "fixture prevented an unexpected deletion");
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var manager = new WorktreeManager(machine);
        var git = new GitWorkspaceService(machine);
        Assert.True(!await manager.RemoveWorktreeAsync(other, linked, force: true, ct: timeout.Token) && removeCalls == 0,
            "A different repository cannot start the Git worktree removal command.");
        Assert.Contains(await git.ListWorktreesAsync(owner, timeout.Token), item => machine.SamePath(linked, item.Path));
        Assert.True(File.Exists(Path.Combine(linked, ".git")));

        var parked = Path.Combine(_root, "parked fixture");
        Directory.Move(linked, parked);
        await RepositoryAsync(linked);
        var replacementContents = await File.ReadAllTextAsync(Path.Combine(linked, "tracked.txt"));
        Assert.False(await manager.RemoveWorktreeAsync(owner, linked, force: true, ct: timeout.Token));
        Assert.Equal(0, removeCalls);
        Assert.Equal(replacementContents, await File.ReadAllTextAsync(Path.Combine(linked, "tracked.txt")));
        Assert.Contains(await git.ListWorktreesAsync(owner, timeout.Token), item => machine.SamePath(linked, item.Path));

        Directory.Delete(linked, recursive: true);
        Directory.Move(parked, linked);
        allowOwnedRemoval = true;
        Assert.True(await manager.RemoveWorktreeAsync(owner, linked, force: false, ct: timeout.Token));
        Assert.Equal(1, removeCalls);
        Assert.False(Directory.Exists(linked));
        Assert.Single(await git.ListWorktreesAsync(owner, timeout.Token));
    }

    [Fact]
    public async Task ManagedWorktreeUsesTheExactCustomBranchAndDoesNotRenameOnCollision()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "checkout"));
        var storage = Path.Combine(_root, "worktrees");
        var manager = new ManagedProjectWorktrees(storage);
        var git = new GitWorkspaceService();
        const string branch = "Review/ABC-124.v2";
        const string changedSpelling = "Review/ABC-124v2";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        // The requested legal spelling must not be reduced to the old lossy spelling.
        var worktree = await manager.CreateAsync(repository, new(), null, branch, null, timeout.Token);
        Assert.True(worktree.Branch == branch && await git.GetCurrentBranchAsync(worktree.ProjectPath, timeout.Token) == branch,
            "A managed worktree uses the exact requested legal Git branch name.");
        Assert.Equal("main", await git.GetCurrentBranchAsync(repository, timeout.Token));
        await GitAsync(repository, "branch", changedSpelling);

        await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(repository, new(), null, branch, null, timeout.Token));
        Assert.Equal(2, (await git.ListWorktreesAsync(repository, timeout.Token)).Count);
        await manager.RemoveAsync(worktree, new(), true, timeout.Token);
        Assert.False(Directory.Exists(worktree.Root));
        Assert.Single(await git.ListWorktreesAsync(repository, timeout.Token));

        var planned = false;
        await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(repository, new(), null, "invalid branch",
            null, timeout.Token, _ => planned = true));
        Assert.False(planned);
    }

    [Fact]
    public async Task RemovingAMissingManagedCheckoutClearsOnlyItsOwnRegistration()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "checkout"));
        var storage = Path.Combine(_root, "managed");
        var manager = new ManagedProjectWorktrees(storage);
        var git = new GitWorkspaceService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var owned = await manager.CreateAsync(repository, new(), null, "fixture-managed", null, timeout.Token);
        var other = Path.Combine(_root, "unrelated worktree");
        await GitAsync(repository, "worktree", "add", "-b", "fixture-unrelated", "--", other);
        // Only disposable fixtures are removed out of band; both Git registrations are left intact.
        Directory.Delete(owned.ProjectPath, recursive: true);
        Directory.Delete(other, recursive: true);
        Assert.Equal(3, (await git.ListWorktreesAsync(repository, timeout.Token)).Count);

        await manager.RemoveAsync(owned, new(), true, timeout.Token);
        var remaining = await git.ListWorktreesAsync(repository, timeout.Token);
        Assert.True(remaining.All(entry => entry.Branch != "fixture-managed"),
            "Removing a vanished managed worktree clears its stale Git registration.");
        Assert.Contains(remaining, entry => entry.Branch == "fixture-unrelated");
        Assert.NotNull(await new WorktreeManager().ResolveCommitAsync(repository, "refs/heads/fixture-managed", timeout.Token));
        Assert.False(Directory.Exists(owned.Root));
        await manager.RemoveAsync(owned, new(), true, timeout.Token);
        Assert.Equal(2, (await git.ListWorktreesAsync(repository, timeout.Token)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagedWorktreeFromATrackedAliasPreservesTheRequestedSubtree(bool nested)
    {
        if (!OperatingSystem.IsLinux()) return;
        var repository = await RepositoryAsync(Path.Combine(_root, "repository"));
        var child = Directory.CreateDirectory(Path.Combine(repository, "nested project")).FullName;
        await File.WriteAllTextAsync(Path.Combine(child, "subtree.txt"), "tracked");
        await GitAsync(repository, "add", "--", "nested project/subtree.txt");
        await GitAsync(repository, "commit", "-qm", "track nested project");
        var alias = Path.Combine(_root, "project alias");
        Directory.CreateSymbolicLink(alias, nested ? child : repository);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "worktrees"));
        ManagedProjectWorktree? result = null;
        var failure = await Record.ExceptionAsync(async () =>
            result = await manager.CreateAsync(alias, new(), null, "fixture-tracked-alias", null, timeout.Token));
        Assert.True(failure is null && result is not null,
            "A tracked project reached through a symlink uses Git's physical root and prefix.");
        var worktree = result!;
        var checkout = Assert.Single(worktree.Checkouts);
        Assert.Equal(repository, checkout.Source);
        Assert.Equal(alias, worktree.ProjectRoot);
        Assert.Equal(nested ? Path.Combine(checkout.Path, "nested project") : checkout.Path, worktree.ProjectPath);
        Assert.True(File.Exists(Path.Combine(worktree.ProjectPath, nested ? "subtree.txt" : "tracked.txt")));
        await manager.RemoveAsync(worktree, new(), true, timeout.Token);
        Assert.False(Directory.Exists(worktree.Root));
        Assert.True(Directory.Exists(alias));
        Assert.True(File.Exists(Path.Combine(child, "subtree.txt")));
    }

    [Fact]
    public async Task WorktreeListRemovesOnlyTheLeadingRefNamespace()
    {
        var repository = await RepositoryAsync(Path.Combine(_root, "checkout"));
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "managed"));
        var git = new GitWorkspaceService();
        const string branch = "feature/refs/heads/cleanup";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var worktree = await manager.CreateAsync(repository, new(), null, branch, null, timeout.Token);
        Assert.Equal(branch, await git.GetCurrentBranchAsync(worktree.ProjectPath, timeout.Token));
        var registered = Assert.Single(await git.ListWorktreesAsync(repository, timeout.Token),
            entry => WorktreeManager.PathsMatch(entry.Path, worktree.ProjectPath));
        Assert.True(registered.Branch == branch, "A Git worktree entry retains internal ref-namespace text in the branch name.");
        await manager.RemoveAsync(worktree, new(), true, timeout.Token);
        Assert.False(Directory.Exists(worktree.Root));
        Assert.Single(await git.ListWorktreesAsync(repository, timeout.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NonRepositoryWorktreeRequestReturnsSafeActionableGuidance(bool folderExists)
    {
        var folder = Path.Combine(_root, "ordinary folder");
        var local = Path.Combine(folder, "unchanged.txt");
        if (folderExists)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(local, "local data");
        }
        var storage = Path.Combine(_root, "worktrees");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await new WorktreeManager().CreateWorktreeAsync(folder, "fixture-branch",
            worktreesRoot: storage, ct: timeout.Token);

        var expected = folderExists
            ? "This folder is not a Git repository. Select a Git checkout and try again."
            : "Could not verify the Git checkout. Check the folder and try again.";
        Assert.True(!result.Success && result.ErrorMessage == expected,
            "A worktree request outside Git receives safe, actionable guidance.");
        Assert.DoesNotContain(folder, result.ErrorMessage!);
        Assert.False(Directory.Exists(storage));
        Assert.Equal(folderExists, Directory.Exists(folder));
        if (folderExists) Assert.Equal("local data", await File.ReadAllTextAsync(local));
    }

    [Theory]
    [InlineData("refs/remotes/origin/", "origin/release/topic")]
    [InlineData("refs/tracking/origin/", "tracking/origin/release/topic")]
    public async Task TrackingStatusUsesConfiguredLocalMappedRefsWithoutFetching(string mappedPrefix, string expectedLabel)
    {
        var repository = Directory.CreateDirectory(Path.Combine(_root, "offline tracking")).FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var environment = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "file",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null"
        };
        await FixtureGit("init", "-qb", "feature");
        await FixtureGit("config", "core.hooksPath", Path.Combine(repository, ".no-hooks"));
        await FixtureGit("config", "user.name", "Fixture");
        await FixtureGit("config", "user.email", "fixture@example.invalid");
        await FixtureGit("config", "commit.gpgsign", "false");
        await File.WriteAllTextAsync(Path.Combine(repository, "tracked.txt"), "unchanged\n");
        await FixtureGit("add", "--", "tracked.txt");
        await FixtureGit("commit", "-qm", "base");
        var initial = await FixtureGit("rev-parse", "HEAD");
        await FixtureGit("commit", "-qm", "ahead", "--allow-empty");
        await FixtureGit("remote", "add", "origin", Path.Combine(_root, "deliberately unavailable remote"));
        await FixtureGit("config", "--replace-all", "remote.origin.fetch", "+refs/heads/*:" + mappedPrefix + "*");
        await FixtureGit("config", "branch.feature.remote", "origin");
        await FixtureGit("config", "branch.feature.merge", "refs/heads/release/topic");
        var trackingRef = mappedPrefix + "release/topic";
        await FixtureGit("update-ref", trackingRef, initial);

        var commands = 0;
        var machine = new ProjectMachine(command: (path, executable, args, input, flags, token) =>
        {
            Assert.Equal("git", executable);
            Assert.Equal("for-each-ref", args[0]);
            Assert.Equal("", flags!["GIT_ALLOW_PROTOCOL"]);
            Interlocked.Increment(ref commands);
            return ProjectMachine.Local.RunAsync(path, executable, args, token, input, flags);
        });
        var workspace = new GitWorkspaceService(machine);
        var refs = await FixtureGit("show-ref");
        var index = Path.Combine(repository, ".git", "index");
        var indexBefore = await File.ReadAllBytesAsync(index);
        var current = await workspace.GetTrackingBranchStatusAsync(repository, "feature", timeout.Token);
        Assert.True(current == new GitTrackingBranchStatus(expectedLabel, 1, 0),
            "Tracking status reports the branch and divergence for the actual configured local tracking ref.");
        Assert.Equal(expectedLabel, await workspace.GetTrackingBranchAsync(repository, "feature", timeout.Token));
        Assert.Equal(refs, await FixtureGit("show-ref"));

        await FixtureGit("update-ref", "-d", trackingRef);
        Assert.Equal(new GitTrackingBranchStatus(expectedLabel, null, null),
            await workspace.GetTrackingBranchStatusAsync(repository, "feature", timeout.Token));
        Assert.Equal(3, commands);
        Assert.Equal(indexBefore, await File.ReadAllBytesAsync(index));

        async Task<string> FixtureGit(params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(repository, "git", args, timeout.Token, environment: environment);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [Fact]
    public async Task AnUnbornCheckoutReportsItsConfiguredBranchWithoutCreatingHead()
    {
        var repository = Directory.CreateDirectory(Path.Combine(_root, "new checkout")).FullName;
        await GitAsync(repository, "init", "-q", "-b", "initial-project-branch");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var workspace = new GitWorkspaceService();
        Assert.True(await workspace.GetCurrentBranchAsync(repository, timeout.Token) == "initial-project-branch",
            "An empty Git checkout reports its configured branch before the first commit.");
        Assert.Null(await new WorktreeManager().ResolveCommitAsync(repository, "HEAD", timeout.Token));

        await GitAsync(repository, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgsign=false", "commit", "--allow-empty", "-qm", "first commit");
        Assert.Equal("initial-project-branch", await workspace.GetCurrentBranchAsync(repository, timeout.Token));
        await GitAsync(repository, "checkout", "--detach", "HEAD");
        Assert.Equal("HEAD", await workspace.GetCurrentBranchAsync(repository, timeout.Token));
    }

    [Fact]
    public async Task FailedNestedCheckoutRollsBackPreviouslyCreatedCheckouts()
    {
        var project = await RepositoryAsync(Path.Combine(_root, "root"));
        var nested = await RepositoryAsync(Path.Combine(project, "nested"));
        await GitAsync(nested, "branch", "already-there");
        var storage = Path.Combine(_root, "worktrees");
        var manager = new ManagedProjectWorktrees(storage);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(project, new(), null, "already-there", null, timeout.Token));
        Assert.Single(await new GitWorkspaceService().ListWorktreesAsync(project, timeout.Token));
        Assert.Single(await new GitWorkspaceService().ListWorktreesAsync(nested, timeout.Token));
        Assert.True(!Directory.Exists(storage) || !Directory.EnumerateFileSystemEntries(storage).Any());
    }

    [Fact]
    public async Task CustomLayoutUsesCurrentApprovalsAndOriginalArguments()
    {
        if (OperatingSystem.IsWindows()) return;
        var project = await RepositoryAsync(Path.Combine(_root, "custom"));
        const string create = """
            if git show-ref --verify --quiet "refs/heads/$T3_WORKTREE_BRANCH"; then
              git worktree add "$T3_WORKTREE_PROJECT_PATH" "$T3_WORKTREE_BRANCH"
            else
              git worktree add -b "$T3_WORKTREE_BRANCH" "$T3_WORKTREE_PROJECT_PATH" "$T3_WORKTREE_BASE"
            fi
            """;
        const string remove = """
            git worktree remove "$T3_WORKTREE_PROJECT_PATH"
            """;
        var file = new ProjectFile(null, "worktree", "none", null, new(create, remove), null);
        var projectFile = Path.Combine(project, "t3.json");
        File.WriteAllText(projectFile, System.Text.Json.JsonSerializer.Serialize(new { worktreeLayout = new { create, remove } }));
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "worktrees"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await Assert.ThrowsAsync<IOException>(() => manager.CreateAsync(project, new(), file, "custom-test", null, timeout.Token));
        var approved = new ProjectConfiguration().ApproveLayout("create", create, true);
        var worktree = await manager.CreateAsync(project, approved, file, "custom-test", null, timeout.Token);
        await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(worktree, approved, true, timeout.Token));
        Assert.True(Directory.Exists(worktree.ProjectPath));
        await manager.RemoveAsync(worktree, approved.ApproveLayout("remove", remove, true), true, timeout.Token);
        Assert.False(Directory.Exists(worktree.Root));
        await manager.RestoreAsync(worktree, approved, timeout.Token);
        Assert.True(File.Exists(Path.Combine(worktree.ProjectPath, "tracked.txt")));
    }

    [Fact]
    public async Task NativeSessionScanReadsOnlyVisibleHistoryAndImportIsIdempotent()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        var home = Directory.CreateDirectory(Path.Combine(_root, "codex")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(home, "sessions", "2026", "12", "03")).FullName;
        var provider = new ProviderInstanceInfo("codex-test", ProviderDriverKind.Codex, "Codex", "", true, true, [],
            new ProviderConfiguration(HomePath: home));
        var transcript = Path.Combine(logs, "rollout-test.jsonl");
        File.WriteAllLines(transcript, [
            System.Text.Json.JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = "logged-session", cwd = project } }),
            """{"type":"event_msg","payload":{"type":"user_message","message":"Review this change"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Review this change"}]}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"bash","arguments":"do not import tool payload"}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"The change is ready"}]}}"""
        ]);
        var setup = new ProviderSetup(_root);
        var candidate = Assert.Single(await setup.ScanNativeSessionsAsync(provider, CancellationToken.None));
        Assert.Equal(project, candidate.Folder);
        var history = await setup.ReadNativeSessionAsync(candidate, CancellationToken.None);
        Assert.Equal(["Review this change", "The change is ready"], history.Messages.Select(item => item.Content));
        var selection = new ModelSelection("codex-test", ProviderDriverKind.Codex, "model", "");
        var turn = new ChatTurnRecord("turn", history.Messages[0].Content, history.Messages[1].Content, "Codex", "model", "", "", [], []);
        var thread = new ThreadRecord("native-thread", "project", "Project", "P", candidate.Title, "Device", ThreadStatus.Completed,
            "", selection, RuntimeMode.Auto, InteractionMode.Default, false, false, [selection.Driver], [turn]) { LastActivityAt = candidate.UpdatedAt };
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root, "workspace.db"));
        Assert.Equal(1, store.ImportProjectHistory("project", project, new(), [thread]));
        Assert.Equal(0, store.ImportProjectHistory("project", project, new(), [thread with { Title = "overwritten" }]));
        Assert.Equal(candidate.Title, Assert.Single(store.ListThreads()).Title);
        Assert.Equal("The change is ready", Assert.Single(Assert.Single(store.SearchThreads("ready")).Turns).AssistantMarkdown);
    }

    [Fact]
    public void PiAndClaudeImportsKeepTheActiveBranchAndExcludeInternalEvents()
    {
        const string pi = """
            {"type":"session","id":"pi-id","cwd":"/tmp/pi"}
            {"type":"message","id":"a","parentId":null,"message":{"role":"user","content":"Question"}}
            {"type":"message","id":"b","parentId":"a","message":{"role":"assistant","content":"Abandoned branch"}}
            {"type":"message","id":"c","parentId":"a","message":{"role":"assistant","content":[{"type":"text","text":"Active branch"}]}}
            """;
        const string claude = """
            {"type":"user","sessionId":"claude-id","cwd":"/tmp/claude","message":{"role":"user","content":"Question"}}
            {"type":"assistant","isSidechain":true,"message":{"role":"assistant","content":"Hidden"}}
            {"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"Answer"},{"type":"tool_use","name":"hidden"}]}}
            """;
        var piProvider = new ProviderInstanceInfo("pi", ProviderDriverKind.Pi, "Pi", "", false, false, [], new(RemoteHost: "fixture"));
        var piHistory = Assert.IsType<NativeSessionHistory>(ProviderSetup.ParseNativeHistory(piProvider, "project/pi.jsonl", pi, DateTimeOffset.Now));
        Assert.Equal(["Question", "Active branch"], piHistory.Messages.Select(item => item.Content));
        var claudeProvider = piProvider with { InstanceId = "claude", Driver = ProviderDriverKind.Claude };
        var claudeHistory = Assert.IsType<NativeSessionHistory>(ProviderSetup.ParseNativeHistory(claudeProvider, "project/claude.jsonl", claude, DateTimeOffset.Now));
        Assert.Equal(["Question", "Answer"], claudeHistory.Messages.Select(item => item.Content));
    }

    [Fact]
    public async Task PerThreadRepositorySelectionOverridesProjectDefaults()
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "project-draft")).FullName;
        var first = await RepositoryAsync(Path.Combine(project, "one"));
        var second = await RepositoryAsync(Path.Combine(project, "two"));
        var settings = new ProjectConfiguration { WorktreeExcludedRepositories = [second] };
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "worktrees"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        // The POSIX layout links excluded repositories back to the project; Windows without
        // developer mode cannot create these links even though its Git worktrees are supported.
        if (OperatingSystem.IsWindows()) return;
        var defaultWorkspace = await manager.CreateAsync(project, settings, null, "default-selection", null, timeout.Token);
        var selectedWorkspace = await manager.CreateAsync(project, settings, null, "override-selection", null, timeout.Token,
            selectedRepositories: new HashSet<string>([second], StringComparer.Ordinal));
        Assert.Equal(first, Assert.Single(defaultWorkspace.Checkouts).Source);
        Assert.Equal(second, Assert.Single(selectedWorkspace.Checkouts).Source);
        Assert.Equal([second], settings.WorktreeExcludedRepositories);
    }

    [Fact]
    public async Task SquashMergeIsRecognizedOnlyForTheCurrentHeadAndRepository()
    {
        var project = await RepositoryAsync(Path.Combine(_root, "squash"));
        await GitAsync(project, "remote", "add", "origin", "https://github.com/fixture/workspace.git");
        string? mergedHead = null;
        var mergeResult = "MERGED";
        var mergeOwner = "another-user";
        var mergeBase = "main";
        var mergeTarget = "github.com/fixture/workspace";
        var machine = new ProjectMachine(command: async (directory, executable, args, input, vars, token) =>
        {
            if (executable != "gh") return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, vars);
            if (args[0] == "repo")
            {
                return args[2] switch
                {
                    "github.com/contributor/workspace" =>
                        (0, """{"nameWithOwner":"contributor/workspace","defaultBranchRef":{"name":"main"},"parent":{"name":"workspace","owner":{"login":"fixture"}}}""", ""),
                    "github.com/fixture/workspace" =>
                        (0, """{"nameWithOwner":"fixture/workspace","defaultBranchRef":{"name":"main"}}""", ""),
                    _ => throw new InvalidOperationException($"Unexpected repository {args[2]}")
                };
            }
            Assert.Equal("--repo", args[2]);
            if (args[3] != mergeTarget) return (0, "[]", "");
            Assert.Contains("merged", args);
            Assert.Contains("feature-worktree", args);
            return (0, System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new { state = mergeResult, headRefName = "feature-worktree", baseRefName = mergeBase, headRefOid = mergedHead,
                    headRepository = new { name = "workspace" }, headRepositoryOwner = new { login = mergeOwner } }
            }), "");
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "worktrees"), machine);
        var worktree = await manager.CreateAsync(project, new(), null, "feature-worktree", null, timeout.Token);
        File.WriteAllText(Path.Combine(worktree.ProjectPath, "tracked.txt"), "merge as squash");
        await GitAsync(worktree.ProjectPath, "commit", "-qam", "feature commit");
        mergedHead = await new WorktreeManager().ResolveCommitAsync(worktree.ProjectPath, "HEAD", timeout.Token);
        await GitAsync(project, "merge", "--squash", "feature-worktree");
        await GitAsync(project, "commit", "-qm", "squash commit");

        Assert.False(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergeOwner = "fixture";
        mergeResult = "CLOSED";
        Assert.False(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergeResult = "MERGED";
        mergeBase = "other";
        Assert.False(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergeBase = "main";
        var rightHead = mergedHead;
        mergedHead = new string('0', 40);
        Assert.False(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergedHead = rightHead;

        Assert.True(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        await GitAsync(project, "remote", "add", "fork", "git@github.com:contributor/workspace.git");
        await GitAsync(project, "config", "branch.feature-worktree.pushRemote", "fork");
        Assert.False(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergeOwner = "contributor";
        Assert.True(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        await GitAsync(project, "remote", "set-url", "origin", "https://github.com/contributor/workspace.git");
        await GitAsync(project, "config", "--unset", "branch.feature-worktree.pushRemote");
        await GitAsync(project, "remote", "remove", "fork");
        Assert.True(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        mergeTarget = "github.com/contributor/workspace";
        Assert.True(await manager.MeetsGitCleanupRuleAsync(worktree, false, true, timeout.Token));
        File.WriteAllText(Path.Combine(worktree.ProjectPath, "untracked"), "must remain");
        await Assert.ThrowsAsync<IOException>(() => manager.RemoveAsync(worktree, new(), true, timeout.Token));
        File.Delete(Path.Combine(worktree.ProjectPath, "untracked"));
        await manager.RemoveAsync(worktree, new(), true, timeout.Token);
        Assert.False(Directory.Exists(worktree.Root));
        Assert.Equal("merge as squash", File.ReadAllText(Path.Combine(project, "tracked.txt")));
    }

    [Theory]
    [InlineData("release/v2", false, null)]
    [InlineData("origin/release/v2", false, null)]
    [InlineData("release/v2", true, null)]
    [InlineData("release/v2", false, "transient")]
    [InlineData("release/v2", false, "foreign")]
    [InlineData("release/v2", true, "transient")]
    public async Task RemoteOnlyWorktreeBaseBecomesTheReopenedComparisonRef(string requested, bool hasExplicitBase, string? lockMode)
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "remote-only-base"));
        await GitAsync(repo, "remote", "add", "origin", Path.Combine(_root, "no-fixture-origin"));
        await GitAsync(repo, "switch", "--detach", "HEAD");
        await File.WriteAllTextAsync(Path.Combine(repo, "tracked.txt"), "release baseline\n");
        await GitAsync(repo, "commit", "-qam", "release fixture");
        var release = (await Run("rev-parse", "HEAD")).StdOut.Trim();
        await GitAsync(repo, "update-ref", "refs/remotes/origin/release/v2", release);
        await GitAsync(repo, "switch", "main");
        await File.WriteAllTextAsync(Path.Combine(repo, "tracked.txt"), "main baseline\n");
        await GitAsync(repo, "commit", "-qam", "main fixture");
        var original = (await Run("rev-parse", "HEAD")).StdOut.Trim();
        await GitAsync(repo, "update-ref", "refs/remotes/origin/main", original);
        await GitAsync(repo, "config", "--local", "fixture.marker", "preserve the repository config");
        var lockPath = Path.Combine(repo, ".git", "config.lock");
        const string foreignLock = "owned by another Git writer";
        Task? releaseLock = null;
        var locked = false;
        var machine = new ProjectMachine(command: async (directory, executable, args, input, env, token) =>
        {
            var result = await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, env);
            // Wait until the real linked checkout exists and the read-only ownership
            // check samples its HEAD, immediately before metadata lock acquisition.
            if (!locked && lockMode is not null && result.ExitCode == 0 && directory != repo &&
                args.SequenceEqual(["rev-parse", "--verify", "HEAD^{commit}"]) &&
                File.Exists(Path.Combine(directory, ".git")))
            {
                locked = true;
                await File.WriteAllTextAsync(lockPath, foreignLock, token);
                var competing = await ProjectMachine.Local.RunAsync(repo, "git",
                    ["config", "--local", "fixture.marker", "must not write"], token);
                Assert.NotEqual(0, competing.ExitCode);
                if (lockMode == "transient")
                    releaseLock = Task.Run(async () =>
                    {
                        await Task.Delay(160);
                        Assert.Equal(foreignLock, await File.ReadAllTextAsync(lockPath));
                        File.Delete(lockPath);
                    });
            }
            return result;
        });
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "remote-only-storage"), machine);
        const string branch = "feature/remote-base";
        if (hasExplicitBase)
            await GitAsync(repo, "config", "--local", $"branch.{branch}.gh-merge-base", "origin/main");
        var opened = await manager.CreateAsync(repo, new(), null, branch, requested, default);
        if (lockMode is not null) Assert.True(locked, "exclusive config lock was installed after actual worktree creation");
        if (releaseLock is not null) await releaseLock;
        if (lockMode == "foreign") Assert.Equal(foreignLock, await File.ReadAllTextAsync(lockPath));
        else Assert.False(File.Exists(lockPath));
        Assert.Equal("preserve the repository config", (await Run("config", "--local", "--get", "fixture.marker")).StdOut.Trim());
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(repo, ".git"), "libercode-worktree-config-*"));
        var actual = await ProjectMachine.Local.RunAsync(opened.ProjectPath, "git", ["rev-parse", "HEAD"], default);
        Assert.Equal(release, actual.StdOut.Trim());
        Assert.Equal(original, (await Run("rev-parse", "HEAD")).StdOut.Trim());
        var config = await Run("config", "--local", "--get", $"branch.{branch}.t3-merge-base");
        if (hasExplicitBase)
        {
            Assert.Equal(1, config.ExitCode);
            Assert.Equal(1, (await Run("config", "--local", "--get", $"branch.{branch}.t3-merge-base-ref")).ExitCode);
            Assert.Equal("origin/main", (await Run("config", "--local", "--get", $"branch.{branch}.gh-merge-base")).StdOut.Trim());
        }
        else if (lockMode == "foreign")
        {
            Assert.Equal(1, config.ExitCode);
            Assert.Equal(1, (await Run("config", "--local", "--get", $"branch.{branch}.t3-merge-base-ref")).ExitCode);
        }
        else
        {
            Assert.True(config.ExitCode == 0 && config.StdOut.Trim() == "release/v2",
                "new remote-based worktree stores its normalized review base");
            Assert.Equal("refs/remotes/origin/release/v2",
                (await Run("config", "--local", "--get", $"branch.{branch}.t3-merge-base-ref")).StdOut.Trim());
        }
        var comparison = await new GitWorkspaceService().GetConfiguredChangesBaseAsync(opened.ProjectPath);
        if (lockMode == "foreign") Assert.NotEqual("refs/remotes/origin/release/v2", comparison?.FullName);
        else Assert.Equal(hasExplicitBase ? "refs/remotes/origin/main" : "refs/remotes/origin/release/v2", comparison?.FullName);
        Assert.False(File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")));

        Task<(int ExitCode, string StdOut, string StdErr)> Run(params string[] args) =>
            ProjectMachine.Local.RunAsync(repo, "git", args, default);
    }

    [Theory]
    [InlineData("ahead")]
    [InlineData("foreign")]
    [InlineData("behind")]
    [InlineData("busy")]
    [InlineData("collision")]
    [InlineData("origin-changed")]
    public async Task OpensOnlyObservedExistingLocalPullRequestBranches(string scenario)
    {
        var repo = await RepositoryAsync(Path.Combine(_root, "open-local-pr-branch"));
        const string branch = "feature/pr-safe", repoName = "demo/view", remote = "https://github.com/demo/view.git";
        await GitAsync(repo, "remote", "add", "origin", remote);
        await GitAsync(repo, "config", "core.hooksPath", Path.Combine(_root, "no-local-hooks"));
        await GitAsync(repo, "config", "protocol.allow", "never");
        await GitAsync(repo, "switch", "-qc", branch);
        await File.WriteAllTextAsync(Path.Combine(repo, "pr.txt"), "Known pull request\n");
        await GitAsync(repo, "add", "--", "pr.txt");
        await GitAsync(repo, "commit", "-qm", "Observed pull request");
        var prHead = await Rev();
        await File.WriteAllTextAsync(Path.Combine(repo, "mine.txt"), "Unpublished user work\n");
        await GitAsync(repo, "add", "--", "mine.txt");
        await GitAsync(repo, "commit", "-qm", "Local work above pull request");
        var localTip = await Rev();
        await GitAsync(repo, "switch", "main");
        await File.WriteAllTextAsync(Path.Combine(repo, "main.txt"), "Main only\n");
        await GitAsync(repo, "add", "--", "main.txt");
        await GitAsync(repo, "commit", "-qm", "Independently advanced main");
        var main = await Rev();
        var ghCalls = 0;
        var metadata = new GitHubSourceControlService(new ProjectMachine(null, (directory, exe, args, _, _, token) =>
        {
            if (exe == "git")
            {
                Assert.Contains(args[0], new[] { "rev-parse", "remote", "config" });
                return ProjectMachine.Local.RunAsync(directory, "git", args, token,
                    environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "" });
            }
            Assert.Equal("gh", exe);
            Assert.Equal(new[] { "pr", "list" }, args.Take(2));
            Assert.Contains("github.com/demo/view", args);
            ghCalls++;
            return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(new[] { new
            {
                number = 91, title = "Local branch proof", state = "OPEN",
                url = "https://github.com/demo/view/pull/91", baseRefName = "main", headRefName = branch,
                headRefOid = scenario == "behind" ? main : prHead,
                headRepository = new { nameWithOwner = scenario == "foreign" ? "other/view" : repoName },
                headRepositoryOwner = new { login = scenario == "foreign" ? "other" : "demo" }
            }}), ""));
        }));
        var (rows, error, _) = await metadata.GetRecentPullRequestSnapshotAsync(repo, includeLocalCheckoutEvidence: true);
        Assert.Null(error);
        var selected = Assert.Single(rows);
        Assert.Null(await metadata.ReadBoundLocalPullRequestBranchAsync(repo, selected with { }, default));
        if (scenario == "origin-changed")
            await GitAsync(repo, "remote", "set-url", "origin", "https://github.com/demo/another.git");
        var authority = await metadata.ReadBoundLocalPullRequestBranchAsync(repo, selected, default);
        if (scenario is "foreign" or "origin-changed")
        {
            Assert.Null(authority);
            Assert.Equal(main, await Rev());
            return;
        }
        Assert.NotNull(authority);
        if (scenario == "collision")
            await File.WriteAllTextAsync(Path.Combine(repo, "mine.txt"), "Untracked caller file\n");
        var refs = (await ProjectMachine.Local.RunAsync(repo, "git", ["show-ref"], default)).StdOut;
        var workspace = new GitWorkspaceService();
        var result = await workspace.OpenObservedLocalPullRequestBranchAsync(authority.Checkout, authority.Branch, authority.HeadObject,
            () => scenario == "busy" ? [new(repo, "Busy native thread")] : [],
            () => true, async token => ReferenceEquals(authority, await metadata.ReadBoundLocalPullRequestBranchAsync(repo, selected, token)));
        Assert.Equal(scenario == "ahead", result.Opened);
        Assert.Equal(scenario == "ahead" ? false : (bool?)null, result.IsOnPullRequestHead);
        Assert.Equal(scenario == "ahead" ? localTip : main, await Rev());
        Assert.Equal(scenario == "ahead" ? branch : "main", await workspace.GetCurrentBranchAsync(repo));
        if (scenario == "ahead") Assert.Equal("Unpublished user work\n", File.ReadAllText(Path.Combine(repo, "mine.txt")));
        if (scenario == "collision") Assert.Equal("Untracked caller file\n", File.ReadAllText(Path.Combine(repo, "mine.txt")));
        if (scenario == "busy") Assert.Equal("Busy native thread", result.Switch.BlockingThreadTitle);
        Assert.Equal(refs, (await ProjectMachine.Local.RunAsync(repo, "git", ["show-ref"], default)).StdOut);
        Assert.Equal(1, ghCalls);
        Assert.False(File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")));

        async Task<string> Rev() => (await ProjectMachine.Local.RunAsync(repo, "git", ["rev-parse", "HEAD"], default)).StdOut.Trim();
    }

    [Theory]
    [InlineData("pinned-parent")]
    [InlineData("other-project")]
    [InlineData("moved-owner")]
    [InlineData("archived-owner")]
    [InlineData("branch-drift")]
    [InlineData("late-archive")]
    [InlineData("late-move")]
    public async Task DelegationFromAManagedContainerChecksOutOnlyTheParentBranchRepositories(string scenario)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct = deadline.Token;
        var project = Directory.CreateDirectory(Path.Combine(_root, "several-repositories")).FullName;
        var a = await RepositoryAsync(Path.Combine(project, "checkout-a"));
        var b = await RepositoryAsync(Path.Combine(project, "checkout-b"));
        var home = Path.Combine(_root, "managed");
        var managed = new ManagedProjectWorktrees(home);
        var config = new ProjectConfiguration { Folders = [new(a, "A"), new(b, "B")] };
        var parentWorkspace = await managed.CreateAsync(project, config, new(null, null, "none", null, null, null),
            "feature/parent", "main", ct, selectedRepositories: new HashSet<string>(ProjectWorkspace.PathComparer) { a });
        var parentCheckout = Assert.Single(parentWorkspace.Checkouts).Path;
        File.WriteAllText(Path.Combine(parentCheckout, "only-parent.txt"), "the unpublished parent bytes");
        await GitAsync(parentCheckout, "add", "only-parent.txt");
        await GitAsync(parentCheckout, "commit", "-qm", "parent-only work");
        if (scenario == "branch-drift")
            await GitAsync(parentCheckout, "switch", "-qc", "feature/moved");
        var aBase = await Git(a, "rev-parse", "HEAD");
        var bBase = await Git(b, "rev-parse", "HEAD");
        var parentTip = await Git(parentCheckout, "rev-parse", "HEAD");
        Assert.NotEqual(aBase, parentTip);
        Assert.Null(await new GitWorkspaceService().GetRepositoryRootAsync(parentWorkspace.ProjectPath, ct));
        var aIndexPath = Path.Combine(a, ".git", "index");
        var parentIndexPath = await Git(parentCheckout, "rev-parse", "--path-format=absolute", "--git-path", "index");
        var aIndex = File.ReadAllBytes(aIndexPath);
        var parentIndex = File.ReadAllBytes(parentIndexPath);
        var bRefs = await Git(b, "show-ref");

        var database = Path.Combine(_root, "delegation.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        var selection = new ModelSelection("local-codex", ProviderDriverKind.Codex, "test-model", "high");
        var parent = store.CreateThread("project", "Project", "Parent", selection, RuntimeMode.Auto);
        store.WriteSetting("project.location:" + parent.ProjectId, project);
        store.WriteManagedWorktree(scenario == "other-project" ? "other-project" : parent.ProjectId, parentWorkspace);
        store.WriteThreadUiStates([KeyValuePair.Create(parent.ThreadId, new ThreadUiState(false, false, scenario == "archived-owner",
            null, false, null, parentWorkspace.Branch, scenario == "moved-owner" ? project : parentWorkspace.ProjectPath))]);

        if (scenario is "late-archive" or "late-move")
        {
            var expected = Assert.IsType<SqliteOrchestrationEngine.ManagedDelegationSource>(
                store.ReadManagedDelegationSource(parent.ThreadId, parent.ProjectId, parentWorkspace.ProjectPath));
            var placeholder = parent with { ThreadId = "fixture-child", Turns = [] };
            var starting = new DelegatedTaskRecord("fixture-task", parent.ThreadId, placeholder.ThreadId, "fixture child",
                selection, DelegationIsolation.Worktree, null, DelegatedTaskState.Starting, null, DateTimeOffset.UtcNow,
                null, WorkingDirectory: parentWorkspace.ProjectPath, RuntimeCeiling: parent.RuntimeMode,
                InteractionCeiling: parent.InteractionMode);
            store.CreateDelegatedChild(placeholder, starting);
            var staged = await managed.CreateDelegationFromContainerAsync(expected.Workspace, "delegate-fixture", ct);
            try
            {
                Assert.Equal(parentTip, await Git(Assert.Single(staged.Checkouts).Path, "rev-parse", "HEAD"));
                using var second = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var state = second.ReadThreadUiStates()[parent.ThreadId];
                second.WriteThreadUiStates([KeyValuePair.Create(parent.ThreadId, scenario == "late-archive"
                    ? state with { IsArchived = true } : state with { WorktreePath = project })]);
                var ready = starting with { WorktreePath = staged.ProjectPath, WorkingDirectory = staged.ProjectPath };
                Assert.False(store.TryBindManagedDelegation(parent.ProjectId, parentWorkspace.ProjectPath, expected, staged, starting, ready));
                var unchanged = Assert.Single(second.ReadDelegatedTasks());
                Assert.Equal(starting.TaskId, unchanged.TaskId);
                Assert.Equal(starting.State, unchanged.State);
                Assert.Equal(starting.WorkingDirectory, unchanged.WorkingDirectory);
                Assert.Null(unchanged.WorktreePath);
                Assert.Null(second.ReadManagedWorktree(staged.ProjectPath));
            }
            finally { await managed.DiscardUnstartedDelegationAsync(staged); }
            Assert.False(Directory.Exists(staged.Root));
            Assert.Equal(aBase, await Git(a, "rev-parse", "HEAD"));
            Assert.Equal(parentTip, await Git(parentCheckout, "rev-parse", "HEAD"));
            return;
        }

        DelegationExecution? observed = null;
        Task<DelegationResult> Run(DelegationExecution call, CancellationToken token)
        {
            Assert.Null(observed);
            observed = call;
            return Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "local fixture reached"));
        }
        // The injectable trusted storage is added by the fix. Old code still
        // exercises the identical receiver against the real non-repository parent.
        var extended = typeof(DelegationCoordinator).GetConstructors().SingleOrDefault(constructor =>
            constructor.GetParameters() is [_, _, _, { ParameterType: var type }] && type == typeof(ManagedProjectWorktrees));
        using var coordinator = extended?.Invoke([store, (Func<DelegationExecution, CancellationToken, Task<DelegationResult>>)Run, null, managed])
            as DelegationCoordinator ?? new DelegationCoordinator(store, Run);
        var template = BuiltInProviderCatalog.GetDefaultInstances().First(item => item.Driver == selection.Driver);
        var receiver = new OrchestratorMcpServer(store, coordinator, () => [template with { InstanceId = selection.InstanceId }],
            new(parent, "current-run", parentWorkspace.ProjectPath));
        const string call = """
          {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"delegate_task","arguments":{"title":"Child Worker","task":"Check proof files","mode":"wait","isolation":"worktree","target":{"providerInstanceId":"local-codex","model":"test-model"}}}}
          """;
        using var response = JsonDocument.Parse((await receiver.HandleJsonRpcLineAsync(call, ct))!);
        using var payload = JsonDocument.Parse(response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
        if (scenario == "pinned-parent")
        {
            Assert.Equal("completed", payload.RootElement.GetProperty("status").GetString());
            Assert.NotNull(observed);
            Assert.NotEqual(parentWorkspace.ProjectPath, observed.Directory);
            Assert.Equal(observed.Directory, payload.RootElement.GetProperty("worktreePath").GetString());
            var childCheckout = Path.Combine(observed.Directory, "checkout-a");
            Assert.Equal(parentTip, await Git(childCheckout, "rev-parse", "HEAD"));
            Assert.Equal("the unpublished parent bytes", File.ReadAllText(Path.Combine(childCheckout, "only-parent.txt")));
            var unselected = new DirectoryInfo(Path.Combine(observed.Directory, "checkout-b"));
            Assert.False(unselected.Exists);
            Assert.Null(unselected.LinkTarget);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var child = Assert.Single(reopened.ListManagedWorktrees(parent.ProjectId), worktree =>
                worktree.ProjectPath == observed.Directory);
            Assert.Equal(a, Assert.Single(child.Checkouts).Source);
            Assert.Equal("refs/heads/" + child.Branch, await Git(childCheckout, "symbolic-ref", "HEAD"));
            Assert.Equal(await Git(a, "rev-parse", "--path-format=absolute", "--git-common-dir"),
                await Git(childCheckout, "rev-parse", "--path-format=absolute", "--git-common-dir"));
            Assert.Empty(child.Links);
        }
        else
        {
            Assert.Equal("failed", payload.RootElement.GetProperty("status").GetString());
            Assert.Null(observed);
            Assert.Single(Directory.EnumerateDirectories(home));
        }
        Assert.Equal(aBase, await Git(a, "rev-parse", "HEAD"));
        Assert.Equal(parentTip, await Git(parentCheckout, "rev-parse", "HEAD"));
        Assert.Equal(bBase, await Git(b, "rev-parse", "HEAD"));
        Assert.Equal(bRefs, await Git(b, "show-ref"));
        Assert.Equal(aIndex, File.ReadAllBytes(aIndexPath));
        Assert.Equal(parentIndex, File.ReadAllBytes(parentIndexPath));

        async Task<string> Git(string directory, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(directory, "git", args, ct);
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [IsolatedNamedDelegationFact]
    public async Task ParentBranchNamesDelegationBaseForExplicitPeerRepository()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = deadline.Token;
        var root = Directory.CreateDirectory(Path.Combine(_root, "ordinary-project-and-peer")).FullName;
        var primary = await RepositoryAsync(Path.Combine(root, "primary"));
        var peer = await RepositoryAsync(Path.Combine(primary, "explicit-peer"));
        var untouched = await RepositoryAsync(Path.Combine(primary, "not-registered"));
        var managed = new ManagedProjectWorktrees(Path.Combine(root, "owned-managed"));
        var primaryMain = await Git(primary, "rev-parse", "HEAD");
        var peerMain = await Git(peer, "rev-parse", "HEAD");
        var untouchedRefs = await Git(untouched, "show-ref");
        await GitAsync(primary, "switch", "-qc", "release");
        await GitAsync(peer, "switch", "-qc", "release");
        await CommitFile(primary, "primary-release-proof.txt", "unpublished exact primary release bytes");
        await CommitFile(peer, "peer-release-proof.txt", "selected exact peer release bytes");
        var primaryTip = await Git(primary, "rev-parse", "HEAD");
        var peerTip = await Git(peer, "rev-parse", "HEAD");
        await GitAsync(peer, "switch", "-q", "main");
        Assert.NotEqual(primaryMain, primaryTip);
        Assert.NotEqual(peerMain, peerTip);
        Assert.NotEqual(primaryTip, peerTip);
        var primaryIndex = await Git(primary, "rev-parse", "--path-format=absolute", "--git-path", "index");
        var peerIndex = await Git(peer, "rev-parse", "--path-format=absolute", "--git-path", "index");
        var primaryIndexBytes = File.ReadAllBytes(primaryIndex);
        var peerIndexBytes = File.ReadAllBytes(peerIndex);
        const string project = "ordinary-base-owner";
        var database = Path.Combine(root, "delegation.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        var selection = new ModelSelection("local-codex", ProviderDriverKind.Codex, "test-model", "high");
        var parent = store.CreateThread(project, "Fixture", "Persisted on release", selection, RuntimeMode.Auto);
        store.WriteSetting($"project.location:{project}", primary);
        store.WriteSetting(ProjectConfiguration.SettingKey(project),
            new ProjectConfiguration { Folders = [new(peer, "Explicit peer")] }.Serialize());
        store.WriteThreadUiStates([KeyValuePair.Create(parent.ThreadId, new ThreadUiState(false, false, false,
            null, false, null, "release", null))]);

        DelegationExecution? observed = null;
        Task<DelegationResult> Run(DelegationExecution call, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Null(observed);
            observed = call;
            return Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "no external agent started"));
        }
        using var coordinator = new DelegationCoordinator(store, Run, managedWorktrees: managed);
        var template = BuiltInProviderCatalog.GetDefaultInstances().First(item => item.Driver == selection.Driver);
        var receiver = new OrchestratorMcpServer(store, coordinator, () => [template with { InstanceId = selection.InstanceId }],
            new(store.GetThread(parent.ThreadId)!, "owned-current-run", primary));
        const string call = """
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"delegate_task","arguments":{"title":"Child Worker","task":"Read fixture proof files only","mode":"wait","isolation":"worktree","target":{"providerInstanceId":"local-codex","model":"test-model"}}}}
            """;
        using var response = JsonDocument.Parse((await receiver.HandleJsonRpcLineAsync(call, ct))!);
        using var payload = JsonDocument.Parse(response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.Equal("completed", payload.RootElement.GetProperty("status").GetString());
        Assert.NotNull(observed);
        Assert.Equal(observed.Directory, payload.RootElement.GetProperty("worktreePath").GetString());
        Assert.NotEqual(primary, observed.Directory);
        using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var allocations = reopened.ListManagedWorktrees(project).Where(x => x.ProjectPath == observed.Directory).ToArray();
        Assert.True(allocations.Length == 1, "the actual delegated ordinary checkout must carry its named base into the registered peer allocation");
        var child = allocations.Single();
        Assert.Equal("release", child.BaseRef);
        Assert.Equal(2, child.Checkouts.Length);
        Assert.Empty(child.Links);
        var primaryLeaf = Assert.Single(child.Checkouts, x => x.Source == primary);
        var peerLeaf = Assert.Single(child.Checkouts, x => x.Source == peer);
        Assert.Equal(primaryTip, primaryLeaf.BaseCommit);
        Assert.Equal(peerTip, peerLeaf.BaseCommit);
        Assert.Equal(primaryTip, await Git(primaryLeaf.Path, "rev-parse", "HEAD"));
        Assert.Equal(peerTip, await Git(peerLeaf.Path, "rev-parse", "HEAD"));
        Assert.Equal("unpublished exact primary release bytes", File.ReadAllText(Path.Combine(primaryLeaf.Path, "primary-release-proof.txt")));
        Assert.Equal("selected exact peer release bytes", File.ReadAllText(Path.Combine(peerLeaf.Path, "peer-release-proof.txt")));
        Assert.Equal(await Git(primary, "rev-parse", "--path-format=absolute", "--git-common-dir"),
            await Git(primaryLeaf.Path, "rev-parse", "--path-format=absolute", "--git-common-dir"));
        Assert.Equal(await Git(peer, "rev-parse", "--path-format=absolute", "--git-common-dir"),
            await Git(peerLeaf.Path, "rev-parse", "--path-format=absolute", "--git-common-dir"));
        Assert.Equal(primaryTip, await Git(primary, "rev-parse", "HEAD"));
        Assert.Equal(peerMain, await Git(peer, "rev-parse", "HEAD"));
        Assert.Equal(untouchedRefs, await Git(untouched, "show-ref"));
        Assert.Equal(primaryIndexBytes, File.ReadAllBytes(primaryIndex));
        Assert.Equal(peerIndexBytes, File.ReadAllBytes(peerIndex));

        async Task CommitFile(string directory, string name, string body)
        {
            File.WriteAllText(Path.Combine(directory, name), body);
            await GitAsync(directory, "add", "--", name);
            await GitAsync(directory, "commit", "-qm", "owned fixture branch proof");
        }
        async Task<string> Git(string directory, params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(directory, "git", args, ct,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0" });
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [IsolatedNamedDelegationFact]
    public async Task DeniedNamedOrdinaryDelegationDoesNotFallBackToAnUncontrolledSingleWorktree()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = deadline.Token;
        var primary = await RepositoryAsync(Path.Combine(_root, "denied-ordinary"));
        var companion = await RepositoryAsync(Path.Combine(primary, "explicit-peer"));
        var manager = new ManagedProjectWorktrees(Path.Combine(_root, "owned-worktrees"));
        using var store = new SqliteOrchestrationEngine(Path.Combine(_root, "delegation.sqlite"));
        const string project = "ordinary-denied";
        var selection = new ModelSelection("retired-provider", ProviderDriverKind.Codex, "test-model", "high");
        var parent = store.CreateThread(project, "Fixture", "Owner", selection, RuntimeMode.Auto);
        store.WriteSetting($"project.location:{project}", primary);
        var configured = new ProjectConfiguration { Folders = [new(companion, "Explicit peer")] };
        store.WriteSetting(ProjectConfiguration.SettingKey(project), configured.Serialize());
        var stale = new DelegationRequest(parent, "inert-manual-owner", primary, selection,
            "Read only the owned test tree", "Child", DelegationIsolation.Worktree, RuntimeMode.Auto, InteractionMode.Default);
        // Persist a newer policy after capturing the old request, but before
        // the coordinator prepares any real checkout for it.
        store.WriteSetting(ProjectConfiguration.SettingKey(project),
            (configured with { DisabledProviderInstances = [selection.InstanceId] }).Serialize());
        var ran = 0;
        using var coordinator = new DelegationCoordinator(store, (execution, token) =>
        {
            Interlocked.Increment(ref ran);
            return Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "must not enter"));
        }, managedWorktrees: manager);
        var task = coordinator.Start(stale);
        var result = await coordinator.WaitAsync(task.TaskId, TimeSpan.FromSeconds(10), ct);
        Assert.False(result.TimedOut);
        Assert.Equal(DelegatedTaskState.Failed, result.Task.State);
        Assert.Null(result.Task.WorktreePath);
        Assert.Equal(0, Volatile.Read(ref ran));
        Assert.Empty(store.ListManagedWorktrees(project));
    }

    private sealed class IsolatedNamedDelegationFactAttribute : FactAttribute
    {
        public IsolatedNamedDelegationFactAttribute()
        {
            var home = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var temp = Path.GetFullPath(Path.GetTempPath());
            // The red revision legitimately allocates a standalone worktree
            // in HOME. Only a dedicated test process can supply that sandbox.
            if (!OperatingSystem.IsLinux() || !Path.GetFileName(home).StartsWith("libercode-", StringComparison.Ordinal) ||
                !temp.StartsWith(Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                Skip = "Run the native delegation fixture with an isolated LiberCode HOME and TMPDIR.";
        }
    }

    private static async Task<string> RepositoryAsync(string path)
    {
        Directory.CreateDirectory(path);
        await GitAsync(path, "init", "-qb", "main");
        await GitAsync(path, "config", "user.name", "LiberCode tests");
        await GitAsync(path, "config", "user.email", "test@example.invalid");
        await GitAsync(path, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(path, "tracked.txt"), Path.GetFileName(path));
        await GitAsync(path, "add", "tracked.txt");
        await GitAsync(path, "commit", "-qm", "fixture");
        return path;
    }

    private static async Task GitAsync(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await stderr);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
