using System.Diagnostics;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ConversationCheckpointTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-git-conversation-checkpoint-");
    private readonly ConversationCheckpoint _checkpoints = new();
    private string Checkout => Path.Combine(_root.FullName, "checkout");
    private static readonly ModelSelection Selection = new("codex-instance", ProviderDriverKind.Codex, "test-model", "");
    private const string Scope = "exact-local-scope";
    private const string NativeSession = "native-thread-a";

    [Fact]
    public async Task StoresRealCommittedStateWithExactNativeTurnThenPreviewsAfterDatabaseReopen()
    {
        if (!OperatingSystem.IsLinux()) return;
        await BeginAsync();
        var database = Path.Combine(_root.FullName, "conversation.db");
        string threadId, firstId, commit;
        using (var engine = new SqliteOrchestrationEngine(database))
        {
            threadId = engine.CreateThread("p", "project", "A", Selection).ThreadId;
            commit = await Git("rev-parse", "HEAD");
            var first = await AppendAsync(engine, threadId, "wire-first");
            firstId = first.TurnId;
            await CommitAsync("next snapshot");
            await AppendAsync(engine, threadId, "wire-second");
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        var durable = reopened.GetThread(threadId)!;
        Assert.Equal("wire-first", durable.Turns[0].Execution?.GitCheckpoint?.NativeTurnId);
        Assert.Equal("wire-second", durable.Turns[1].Execution?.GitCheckpoint?.NativeTurnId);
        var tip = await Git("rev-parse", "HEAD");
        var index = Path.Combine(Checkout, ".git", "index");
        var before = await File.ReadAllBytesAsync(index);
        var preview = await _checkpoints.PreviewAsync(durable, firstId, Checkout, Scope);
        Assert.Equal(new ConversationCheckpointPreview(GitRollbackPreflightStatus.Ready, tip, commit, "refs/heads/fixture"), preview);
        Assert.Equal(GitRollbackPreflightStatus.AlreadyAtCheckpoint,
            (await _checkpoints.PreviewAsync(durable, durable.Turns[1].TurnId, Checkout, Scope)).Status);
        Assert.Equal(before, await File.ReadAllBytesAsync(index));
        Assert.Equal(tip, await Git("rev-parse", "HEAD"));
        Assert.Equal("next snapshot", await File.ReadAllTextAsync(Path.Combine(Checkout, "tracked.txt")));
        Assert.Equal(2, reopened.GetThread(threadId)!.Turns.Count);
    }

    [Fact]
    public async Task PreservesDirtyStateAndRejectsForeignOwnerScopeSessionAndPhysicalCheckout()
    {
        if (!OperatingSystem.IsLinux()) return;
        await BeginAsync();
        using var engine = new SqliteOrchestrationEngine(Path.Combine(_root.FullName, "conversation.db"));
        var threadId = engine.CreateThread("p", "project", "A", Selection).ThreadId;
        var first = await AppendAsync(engine, threadId, "wire-first");
        var thread = engine.GetThread(threadId)!;
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            (await _checkpoints.PreviewAsync(thread with { ThreadId = "another-owner" }, first.TurnId, Checkout, Scope)).Status);
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            (await _checkpoints.PreviewAsync(thread, first.TurnId, Checkout, "switched-account-scope")).Status);
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            (await _checkpoints.PreviewAsync(thread with { Status = ThreadStatus.Running }, first.TurnId, Checkout, Scope)).Status);
        var cloned = Path.Combine(_root.FullName, "clone");
        await GitAt(_root.FullName, "clone", "--local", "--no-hardlinks", "--", Checkout, cloned);
        Assert.Equal(GitRollbackPreflightStatus.CheckoutChanged,
            (await _checkpoints.PreviewAsync(thread, first.TurnId, cloned, Scope)).Status);

        var before = await _checkpoints.BindCheckoutAsync(Checkout);
        var untracked = Path.Combine(Checkout, "local.txt");
        await File.WriteAllTextAsync(untracked, "keep this");
        Assert.Null(await _checkpoints.CaptureAsync(Checkout, before!, threadId, Guid.NewGuid().ToString("N"), "wire-dirty"));
        Assert.Equal(GitRollbackPreflightStatus.DirtyCheckout,
            (await _checkpoints.PreviewAsync(thread, first.TurnId, Checkout, Scope)).Status);
        Assert.Equal("keep this", await File.ReadAllTextAsync(untracked));
        File.Delete(untracked);

        var foreignExecution = first.Execution! with { SessionId = "new-native-thread", ApplicationRunId = Guid.NewGuid().ToString("N"), GitCheckpoint = null };
        engine.AppendTurn(threadId, "another prompt", "another reply", Selection, execution: foreignExecution);
        Assert.Equal(GitRollbackPreflightStatus.InvalidExpectation,
            (await _checkpoints.PreviewAsync(engine.GetThread(threadId)!, first.TurnId, Checkout, Scope)).Status);
        var fork = engine.ForkThread(threadId, "forked", first.TurnId);
        Assert.Null(Assert.Single(fork.Turns).Execution?.GitCheckpoint);
    }

    [Fact]
    public async Task RejectsGitlinksBeforeProbingNestedRepositoryStatus()
    {
        if (!OperatingSystem.IsLinux()) return;
        await BeginAsync();
        var commit = await Git("rev-parse", "HEAD");
        await Git("update-index", "--add", "--cacheinfo", $"160000,{commit},child");
        await Git("commit", "-m", "gitlink fixture");
        var preflight = new GitRollbackPreflight();
        var expectation = Assert.IsType<GitRollbackExpectation>(await preflight.CaptureExpectationAsync(Checkout, commit));
        Assert.Equal(GitRollbackPreflightStatus.UnsupportedSubmodules, await preflight.InspectAsync(Checkout, expectation));
        var binding = await _checkpoints.BindCheckoutAsync(Checkout);
        Assert.Null(await _checkpoints.CaptureAsync(Checkout, binding!, "owner", Guid.NewGuid().ToString("N"), "wire-turn"));
    }

    private async Task<ChatTurnRecord> AppendAsync(SqliteOrchestrationEngine engine, string threadId, string nativeTurn)
    {
        var binding = Assert.IsType<string>(await _checkpoints.BindCheckoutAsync(Checkout));
        var run = Guid.NewGuid().ToString("N");
        var checkpoint = Assert.IsType<GitTurnCheckpoint>(
            await _checkpoints.CaptureAsync(Checkout, binding, threadId, run, nativeTurn));
        return engine.AppendTurn(threadId, "fixture prompt", "fixture response", Selection,
            execution: new(Selection, null, null, Scope, NativeSession, ProviderCompletedAt: DateTimeOffset.UtcNow,
                ApplicationRunId: run, NativeSessionConfirmed: true, GitCheckpoint: checkpoint));
    }

    private async Task BeginAsync()
    {
        Directory.CreateDirectory(Checkout);
        await Git("init", "-b", "fixture");
        await Git("config", "user.name", "fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(Checkout, ".fixture-no-hooks"));
        await CommitAsync("initial snapshot");
    }

    private async Task CommitAsync(string contents)
    {
        await File.WriteAllTextAsync(Path.Combine(Checkout, "tracked.txt"), contents);
        await Git("add", "--", "tracked.txt");
        await Git("commit", "-m", "snapshot");
    }

    private Task<string> Git(params string[] args) => GitAt(Checkout, args);
    private async Task<string> GitAt(string path, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = path };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _root.Delete(recursive: true);
}
