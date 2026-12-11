using System.Collections.Concurrent;
using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class T3WorktreeKeyedLockTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-worktree-fifo-");
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task NativeAddsAreFifoAcrossManagersAndLinkedCheckoutsSharingOneCommonDirectory()
    {
        var source = await NewRepository("source");
        var linked = Path.Combine(_temp.FullName, "linked");
        await RequireGit(source, "worktree", "add", "-b", "linked-anchor", "--", linked, "HEAD");
        linked = (await RequireGit(linked, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
        var gate = await Gate(source, linked);
        Assert.Equal(gate.Common(source), gate.Common(linked));

        var held = gate.Hold("fixture-first");
        var first = Add(gate.Manager(), source, "fixture-first");
        await held.Entered.Task.WaitAsync(Deadline);
        var second = Add(gate.Manager(), linked, "fixture-second");
        var third = Add(gate.Manager(), source, "fixture-third");
        Assert.Equal(new[] { "fixture-first" }, gate.Mutations);
        Assert.True(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
        held.Release.SetResult();
        var results = await Task.WhenAll(first, second, third).WaitAsync(Deadline);
        Assert.All(results, result => Assert.True(result.Success, result.ErrorMessage));
        Assert.Equal(new[] { "fixture-first", "fixture-second", "fixture-third" }, gate.Mutations);
        foreach (var result in results)
            Assert.Equal(result.BranchName, (await RequireGit(result.WorktreePath, "branch", "--show-current")).Trim());
        Assert.False(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
    }

    [Fact]
    public async Task DifferentRepositoryFinishesWhileBusyKeyKeepsItsQueuedRunOrder()
    {
        var a = await NewRepository("repository-a");
        var b = await NewRepository("repository-b");
        var gate = await Gate(a, b);
        var held = gate.Hold("fixture-busy-first");
        var first = Add(gate.Manager(), a, "fixture-busy-first");
        await held.Entered.Task.WaitAsync(Deadline);
        var second = Add(gate.Manager(), a, "fixture-busy-second");
        var third = Add(gate.Manager(), a, "fixture-busy-third");
        var other = await Add(gate.Manager(), b, "fixture-other").WaitAsync(Deadline);
        Assert.True(other.Success, other.ErrorMessage);
        Assert.False(first.IsCompleted);
        Assert.Equal(new[] { "fixture-busy-first", "fixture-other" }, gate.Mutations);
        Assert.False(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(b)));
        held.Release.SetResult();
        Assert.All(await Task.WhenAll(first, second, third).WaitAsync(Deadline), result => Assert.True(result.Success, result.ErrorMessage));
        Assert.Equal(new[] { "fixture-busy-first", "fixture-other", "fixture-busy-second", "fixture-busy-third" }, gate.Mutations);
    }

    [Fact]
    public async Task AbandonedWaiterNeverMutatesAndActualGitFailureReleasesTheKey()
    {
        var source = await NewRepository("source");
        var gate = await Gate(source);
        var held = gate.Hold("fixture-clash");
        var failing = Add(gate.Manager(), source, "fixture-clash");
        await held.Entered.Task.WaitAsync(Deadline);
        using var abandoned = new CancellationTokenSource();
        var dropped = Add(gate.Manager(), source, "fixture-abandoned", abandoned.Token);
        var waiting = Add(gate.Manager(), source, "fixture-successor");
        abandoned.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await dropped.WaitAsync(Deadline));
        Assert.True(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
        Assert.Equal(new[] { "fixture-clash" }, gate.Mutations);
        await RequireGit(source, "branch", "fixture-clash");
        held.Release.SetResult();
        var failed = await failing.WaitAsync(Deadline);
        Assert.False(failed.Success);
        Assert.True((await waiting.WaitAsync(Deadline)).Success);
        Assert.False(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
        Assert.False(Directory.Exists(Path.Combine(_temp.FullName, "worktrees", "fixture-abandoned")));
        Assert.Equal(new[] { "fixture-clash", "fixture-successor" }, gate.Mutations);
    }

    [Fact]
    public async Task HolderUsesCallersCancellationAndQueuedRemovalDoesNotRunAheadOfIt()
    {
        var source = await NewRepository("source");
        var gate = await Gate(source);
        var removable = await Add(gate.Manager(), source, "fixture-removable").WaitAsync(Deadline);
        Assert.True(removable.Success, removable.ErrorMessage);
        using var caller = new CancellationTokenSource();
        var held = gate.Hold("fixture-cancelled-owner");
        var active = Add(gate.Manager(), source, "fixture-cancelled-owner", caller.Token);
        Assert.Equal(caller.Token, await held.Entered.Task.WaitAsync(Deadline));
        var rechecked = false;
        var remove = gate.Manager().RemoveValidatedWorktreeAsync(source, removable.WorktreePath, force: false, async token =>
        {
            token.ThrowIfCancellationRequested();
            Assert.True(caller.IsCancellationRequested);
            Assert.True(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
            rechecked = true;
            return (await RequireGit(removable.WorktreePath, "branch", "--show-current")).Trim() == removable.BranchName;
        }, default);
        Assert.False(rechecked);
        Assert.True(Directory.Exists(removable.WorktreePath));
        Assert.False(remove.IsCompleted);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await active.WaitAsync(Deadline));
        Assert.True(await remove.WaitAsync(Deadline));
        Assert.True(rechecked);
        Assert.False(Directory.Exists(removable.WorktreePath));
        Assert.False(Directory.Exists(Path.Combine(_temp.FullName, "worktrees", "fixture-cancelled-owner")));
        Assert.False(WorktreeManager.IsLocalRepositoryMutationActive(gate.Common(source)));
        Assert.Equal(new[] { "fixture-removable", "fixture-cancelled-owner", "remove" }, gate.Mutations);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RemovesARegisteredWorktreeFromOutsideTheTargetEvenWhenInvokedInsideIt(bool nested, bool bare)
    {
        var checkout = await NewRepository("source");
        var source = checkout;
        if (bare)
        {
            source = Path.Combine(_temp.FullName, "bare repository.git");
            await RequireGit(checkout, "clone", "--bare", "--", checkout, source);
        }
        var target = Path.Combine(_temp.FullName, "linked workspace");
        await RequireGit(source, "worktree", "add", "-b", "self-removal", "--", target, "HEAD");
        target = (await RequireGit(target, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
        var inside = nested ? Directory.CreateDirectory(Path.Combine(target, "child")).FullName : target;
        var commit = await RequireGit(source, "rev-parse", "HEAD");
        var sourceFile = await File.ReadAllBytesAsync(Path.Combine(checkout, "tracked.txt"));
        var removalDirectories = new List<string>();

        var machine = new ProjectMachine(command: async (directory, executable, args, input, environment, token) =>
        {
            if (args.Take(2).SequenceEqual(new[] { "worktree", "remove" }))
            {
                removalDirectories.Add(directory);
                // Some hosts keep a process's current directory open and cannot
                // delete it. Model that constraint, then run real Git elsewhere.
                if (ProjectWorkspace.ContainsFolder(target, directory))
                    return (128, "", "fixture: running inside the directory to be removed");
            }
            return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, environment);
        });

        Assert.True(await new WorktreeManager(machine).RemoveWorktreeAsync(inside, target, force: false),
            "A registered worktree can be removed when the request originated inside its directory.");
        Assert.True(WorktreeManager.PathsMatch(source, Assert.Single(removalDirectories)));
        Assert.False(Directory.Exists(target));
        Assert.DoesNotContain(await new GitWorkspaceService().ListWorktreesAsync(source),
            item => WorktreeManager.PathsMatch(item.Path, target));
        Assert.Equal(commit, await RequireGit(source, "rev-parse", "HEAD"));
        Assert.Equal(sourceFile, await File.ReadAllBytesAsync(Path.Combine(checkout, "tracked.txt")));
    }

    private Task<WorktreeCreationResult> Add(WorktreeManager manager, string source, string name, CancellationToken token = default)
    {
        var storage = Path.Combine(_temp.FullName, "worktrees");
        return manager.CreateWorktreeAsync(source, name, "HEAD", storage, token, destination: Path.Combine(storage, name));
    }

    [Fact]
    public async Task GeneratedWorktreesUseConfiguredRepositoryFolderAndKeepOldContents()
    {
        var source = await NewRepository("source");
        var root = Directory.CreateDirectory(Path.Combine(_temp.FullName, "chosen-worktrees")).FullName;
        var manager = new WorktreeManager();
        var first = await manager.CreateWorktreeAsync(source, "feature/custom-dir", "HEAD", root);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(Path.GetDirectoryName(first.WorktreePath) == Path.Combine(root, Path.GetFileName(source)),
            "The generated checkout sits under the requested repository folder.");
        Assert.Matches("^feature-custom-dir-[0-9a-f]{16}$", Path.GetFileName(first.WorktreePath));
        Assert.True(Directory.Exists(first.WorktreePath));
        Assert.True(await manager.RemoveWorktreeAsync(source, first.WorktreePath, force: false));
        await RequireGit(source, "branch", "-d", "feature/custom-dir");
        Directory.CreateDirectory(first.WorktreePath);
        await File.WriteAllTextAsync(Path.Combine(first.WorktreePath, "notes.txt"), "keep these notes");
        var second = await manager.CreateWorktreeAsync(source, "feature/custom-dir", "HEAD", root);
        Assert.True(second.Success, second.ErrorMessage);
        Assert.NotEqual(first.WorktreePath, second.WorktreePath);
        Assert.Equal("feature/custom-dir", (await RequireGit(second.WorktreePath, "branch", "--show-current")).Trim());
        var note = Assert.Single(Directory.GetFiles(first.WorktreePath));
        Assert.Equal("keep these notes", await File.ReadAllTextAsync(note));
        var relative = await manager.CreateWorktreeAsync(source, "feature/relative-dir", "HEAD", "relative/worktrees");
        Assert.False(relative.Success);
        Assert.Contains("absolute", relative.ErrorMessage ?? "", StringComparison.Ordinal);

        // A fake POSIX machine exercises drive-root rejection without letting
        // a failing assertion ever create anything outside the temp fixture.
        var observed = new List<string>();
        var simulated = new ProjectMachine("inert-test-host", (_, executable, args, _, _, _) =>
        {
            observed.Add(executable + ":" + args[0]);
            if (executable == "git" && args[0] == "rev-parse")
                return Task.FromResult((0, "/fixture/repository\n\n", ""));
            if (executable == "git" && args[0] == "check-ref-format")
                return Task.FromResult((0, "feature/root-dir\n", ""));
            throw new InvalidOperationException("The simulated root selection must never run a worktree mutation.");
        });
        var driveRoot = await new WorktreeManager(simulated)
            .CreateWorktreeAsync("/fixture/repository", "feature/root-dir", "HEAD", "/");
        Assert.False(driveRoot.Success);
        Assert.Contains("drive root", driveRoot.ErrorMessage ?? "", StringComparison.Ordinal);
        Assert.Equal(["git:rev-parse", "git:check-ref-format"], observed);
    }

    [Fact]
    public async Task GeneratedWorktreePathsRemainDistinctAcrossSameBasenameAndSimilarBranchNames()
    {
        var root = Directory.CreateDirectory(Path.Combine(_temp.FullName, "chosen-worktrees")).FullName;
        var paths = new HashSet<string>(ProjectWorkspace.PathComparer);
        var manager = new WorktreeManager();
        foreach (var owner in new[] { "one", "two" })
        {
            Directory.CreateDirectory(Path.Combine(_temp.FullName, owner));
            var source = await NewRepository(Path.Combine(owner, "repository"));
            foreach (var branch in new[] { "feat/a", "feat-a" })
            {
                var result = await manager.CreateWorktreeAsync(source, branch, "HEAD", root);
                Assert.True(result.Success, result.ErrorMessage);
                Assert.True(paths.Add(result.WorktreePath));
                Assert.Equal(branch, (await RequireGit(result.WorktreePath, "branch", "--show-current")).Trim());
            }
        }
        Assert.Equal(4, paths.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterGitAddsBeforeClaimRollsBackOnlyTheOwnedDirectoryAndBranch(bool linked)
    {
        var repo = await NewRepository("source");
        var cwd = repo;
        if (linked)
        {
            cwd = Path.Combine(_temp.FullName, "linked-fixture");
            await RequireGit(repo, "worktree", "add", "--detach", cwd, "HEAD");
        }
        var root = Directory.CreateDirectory(Path.Combine(_temp.FullName, "claim-tests")).FullName;
        var target = Path.Combine(root, "cancelled ü");
        const string branch = "t3/cancel";
        using var cancellation = new CancellationTokenSource();
        var completedAdd = false;
        var executor = new ProjectMachine(command: async (directory, executable, args, input, _, token) =>
        {
            Assert.Equal("git", executable);
            var result = await RunGit(directory, args, input, token);
            if (result.ExitCode == 0 && args.Count >= 2 && args[0] == "worktree" && args[1] == "add")
            {
                completedAdd = true;
                cancellation.Cancel();
            }
            return result;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WorktreeManager(executor).CreateWorktreeAsync(cwd, branch, "HEAD", root,
                cancellation.Token, destination: target));
        Assert.True(completedAdd);
        Assert.False(Directory.Exists(target));
        Assert.Empty((await RequireGit(repo, "branch", "--list", branch)).Trim());
        Assert.DoesNotContain("branch refs/heads/" + branch, await RequireGit(repo, "worktree", "list", "--porcelain"),
            StringComparison.Ordinal);
        Assert.True(Directory.Exists(cwd));

        var retry = await new WorktreeManager().CreateWorktreeAsync(cwd, branch, "HEAD", root, destination: target);
        Assert.True(retry.Success, retry.ErrorMessage);
        Assert.Equal(branch, (await RequireGit(target, "branch", "--show-current")).Trim());
    }

    private async Task<string> NewRepository(string name)
    {
        var path = _temp.CreateSubdirectory(name).FullName;
        await RequireGit(path, "init", "-b", "fixture-main");
        await RequireGit(path, "config", "core.hooksPath", Path.Combine(path, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(path, "tracked.txt"), "fixture");
        await RequireGit(path, "add", "--", "tracked.txt");
        await RequireGit(path, "-c", "user.email=test@example.invalid", "-c", "user.name=Fixture", "-c", "commit.gpgsign=false",
            "commit", "-qm", "fixture");
        return (await RequireGit(path, "rev-parse", "--show-toplevel")).TrimEnd('\r', '\n');
    }

    private static async Task<ControlledGit> Gate(params string[] checkouts)
    {
        var probes = new Dictionary<string, (string RootAndPrefix, string CommonDirectory)>(StringComparer.Ordinal);
        foreach (var checkout in checkouts)
        {
            var root = await RequireGit(checkout, "rev-parse", "--show-toplevel", "--show-prefix");
            var common = await RequireGit(checkout, "rev-parse", "--path-format=absolute", "--git-common-dir");
            probes.Add(checkout, (root, common));
        }
        return new(probes);
    }

    private static async Task<string> RequireGit(string directory, params string[] args)
    {
        var result = await RunGit(directory, args, null, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut;
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunGit(string directory, IReadOnlyList<string> args,
        string? input, CancellationToken token)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return ProjectMachine.RunProcessAsync(start, input, token);
    }

    private sealed class Hold
    {
        public TaskCompletionSource<CancellationToken> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ControlledGit(IReadOnlyDictionary<string, (string RootAndPrefix, string CommonDirectory)> probes)
    {
        private readonly ConcurrentDictionary<string, Hold> _barriers = new();
        public ConcurrentQueue<string> Mutations { get; } = new();
        public string Common(string checkout) => probes[checkout].CommonDirectory.TrimEnd('\r', '\n');

        public Hold Hold(string name) => _barriers.GetOrAdd(name, new Hold());
        public WorktreeManager Manager() => new(new ProjectMachine(command: Invoke));

        private async Task<(int ExitCode, string StdOut, string StdErr)> Invoke(string directory, string program,
            IReadOnlyList<string> args, string? input, IReadOnlyDictionary<string, string>? environment, CancellationToken token)
        {
            Assert.Equal("git", program);
            token.ThrowIfCancellationRequested();
            // Capture real read-only preflight results once, then return them
            // synchronously to make enqueue order deterministic. Every
            // mutation below still executes Git against the disposable repo.
            if (probes.TryGetValue(directory, out var probe))
            {
                if (args.SequenceEqual(new[] { "rev-parse", "--show-toplevel", "--show-prefix" })) return (0, probe.RootAndPrefix, "");
                if (args.SequenceEqual(new[] { "rev-parse", "--path-format=absolute", "--git-common-dir" })) return (0, probe.CommonDirectory, "");
            }
            if (args is ["worktree", "add", "-b", var branch, ..])
            {
                Mutations.Enqueue(branch);
                if (_barriers.TryGetValue(branch, out var barrier))
                {
                    barrier.Entered.TrySetResult(token);
                    await barrier.Release.Task.WaitAsync(Deadline, token);
                }
            }
            else if (args is ["worktree", "remove", ..]) Mutations.Enqueue("remove");
            return await RunGit(directory, args, input, token);
        }
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
