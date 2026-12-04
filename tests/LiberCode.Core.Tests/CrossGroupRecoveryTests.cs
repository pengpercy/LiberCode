using System.Diagnostics;
using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Lifecycle;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CrossGroupRecoveryTests
{
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "offline", "");

    [PosixFact]
    public async Task ShutdownAndConfirmedSettlementPreserveRichDraftAmbiguousQueueAndDirtyWorktree()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-b75-cross-recovery-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = deadline.Token;
            var preflight = new GitRollbackPreflight();
            var (checkout, checkpoint, metadata) = await CreateLinkedCheckout(fixture, token);
            var confirmed = Assert.IsType<GitRollbackExpectation>(await preflight.CaptureExpectationAsync(checkout, checkpoint, token));
            Assert.Equal(GitRollbackPreflightStatus.Ready, await preflight.InspectAsync(checkout, confirmed, token));

            var path = Path.Combine(checkout, "tracked.txt");
            var originalBytes = await File.ReadAllBytesAsync(path, token);
            var stateDir = fixture.CreateSubdirectory("state");
            var db = Path.Combine(stateDir.FullName, "workspace.sqlite");
            var materialized = Path.Combine(stateDir.FullName, "settled-attachment.txt");
            var confirmedId = Guid.NewGuid();
            var unresolvedId = Guid.NewGuid();
            const string draftBody = "  keep this rich draft\n";
            const string queueBody = "confirmed fixture prompt";
            const string response = "completed before shutdown";
            var providerCompleted = DateTimeOffset.UnixEpoch.AddHours(1);
            string source, unresolvedThread, anchor, completedTurnId;
            ComposerQueueAttachment attachment, orphan;
            using (var store = new SqliteOrchestrationEngine(db) { SettlementCommandTimeoutSeconds = 1 })
            {
                source = store.CreateThread("fixture-project", "Fixture", "Rich draft", Model).ThreadId;
                unresolvedThread = store.CreateThread("fixture-project", "Fixture", "Unknown result", Model).ThreadId;
                anchor = store.AppendTurn(source, "earlier prompt", "earlier reply", Model).TurnId;
                attachment = await Snapshot(store, originalBytes, "tracked.txt", token);
                orphan = await Snapshot(store, "unreferenced fixture"u8.ToArray(), "orphan.txt", token);
                await store.QueuedFiles.CopyVerifiedAsync(attachment, materialized, token);
                store.WriteComposerDraft(source, draftBody, anchor, [attachment]);
                Assert.True(store.TryStashComposerDraft(source, draftBody, anchor, [attachment]));

                Assert.True(store.TryQueueComposerPrompt(new(confirmedId, source, queueBody, Model,
                    RuntimeMode.ApprovalRequired, InteractionMode.Plan, 1, ReplyTurnId: anchor, Attachments: [attachment]), promote: false));
                Assert.True(store.TryQueueComposerPrompt(new(unresolvedId, unresolvedThread, "possibly delivered", Model,
                    RuntimeMode.ApprovalRequired, InteractionMode.Plan, 1), promote: false));
                Assert.True(store.TryClaimComposerPrompt(source, confirmedId));
                Assert.True(store.TryClaimComposerPrompt(unresolvedThread, unresolvedId));

                // The original is edited in the linked worktree after capturing the
                // snapshot. SQLite files and the durable copy are outside this worktree.
                await File.WriteAllTextAsync(path, "unsaved working-tree change", token);
                await File.WriteAllTextAsync(Path.Combine(checkout, "optional-untracked.txt"), "must remain untracked", token);
                var index = Path.Combine(metadata, "index");
                var head = Path.Combine(metadata, "HEAD");
                var indexBefore = await File.ReadAllBytesAsync(index, token);
                var headBefore = await File.ReadAllBytesAsync(head, token);
                var indexWriteBefore = File.GetLastWriteTimeUtc(index);
                Assert.Equal(GitRollbackPreflightStatus.DirtyCheckout, await preflight.InspectAsync(checkout, confirmed, token));

                var owner = new BackgroundWorkGate();
                using var admitted = Assert.IsType<BackgroundWorkGate.Request>(owner.TryBeginDistinct("synthetic-provider"));
                using var throwingCallback = owner.Token.Register(static () => throw new InvalidOperationException("fixture callback"));
                Assert.Null(owner.TryBeginDistinct("synthetic-provider"));
                using var contender = OpenPrivateWriter(db);
                using var writeLock = contender.BeginTransaction(deferred: false);
                var attempts = 0;
                int? firstFailure = null;
                var receipt = new TurnExecutionInfo(Model, null, null, Status: ThreadStatus.Completed,
                    ProviderCompletedAt: providerCompleted, LocalSettlementStartedAt: providerCompleted.AddSeconds(1),
                    ComposerQueueId: confirmedId);
                var reply = new TurnReplyReference(source, anchor, "earlier reply");
                var committed = await TurnSettlementWrite.PersistAsync(() =>
                {
                    attempts++;
                    try
                    {
                        if (attempts == 2) Assert.True(admitted.Cancellation.IsCancellationRequested);
                        return store.AppendTurn(source, queueBody, response, Model,
                            attachments: [new(attachment.Name, attachment.MimeType, materialized)],
                            execution: receipt, replyTo: reply);
                    }
                    catch (SqliteException error) when (attempts == 1)
                    {
                        // Wait on a real competing write, then close admission while
                        // the confirmed local append is between its two attempts.
                        firstFailure = error.SqliteErrorCode;
                        Assert.True(owner.Close());
                        Assert.Equal(1, owner.CancellationFailureCount);
                        Assert.Null(owner.TryBeginDistinct("synthetic-provider"));
                        Assert.Null(owner.TryBegin());
                        writeLock.Rollback();
                        throw;
                    }
                }, providerConfirmed: true);
                Assert.True(firstFailure is 5 or 6);
                Assert.Equal(2, attempts);
                Assert.False(owner.Close());
                completedTurnId = committed.TurnId;

                Assert.Equal(GitRollbackPreflightStatus.DirtyCheckout, await preflight.InspectAsync(checkout, confirmed, token));
                Assert.Equal(confirmed.Tip, await GitAt(fixture, checkout, token, "rev-parse", "HEAD"));
                Assert.Equal(indexBefore, await File.ReadAllBytesAsync(index, token));
                Assert.Equal(headBefore, await File.ReadAllBytesAsync(head, token));
                Assert.Equal(indexWriteBefore, File.GetLastWriteTimeUtc(index));
                Assert.Equal("unsaved working-tree change", await File.ReadAllTextAsync(path, token));
                Assert.Equal("must remain untracked", await File.ReadAllTextAsync(Path.Combine(checkout, "optional-untracked.txt"), token));
            }

            using var reopened = new SqliteOrchestrationEngine(db);
            var uncertain = Assert.Single(reopened.ReadComposerQueue());
            Assert.Equal(unresolvedId, uncertain.Id);
            Assert.Equal(unresolvedThread, uncertain.ThreadId);
            Assert.True(uncertain.Claimed);
            Assert.False(reopened.TryClaimComposerPrompt(unresolvedThread, unresolvedId));
            Assert.False(reopened.TryClaimComposerPrompt(source, confirmedId));
            Assert.Empty(reopened.GetThread(unresolvedThread)!.Turns);
            var saved = Assert.Single(reopened.GetThread(source)!.Turns, turn => turn.Execution?.ComposerQueueId == confirmedId);
            Assert.Equal(completedTurnId, saved.TurnId);
            Assert.Equal(response, saved.AssistantMarkdown);
            Assert.Equal(providerCompleted, saved.Execution!.ProviderCompletedAt);
            Assert.Equal(new TurnReplyReference(source, anchor, "earlier reply"), saved.ReplyTo);
            var messageFile = Assert.Single(saved.Attachments!);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(messageFile.FilePath, token));
            Assert.Equal(2, reopened.GetEvents(source).Count(item => item.EventType == "turn.completed")); // Anchor + one settlement.

            var choice = Assert.Single(reopened.ListThreadComposerStash(source));
            Assert.True(choice.HasReply);
            Assert.True(choice.HasAttachments);
            Assert.Null(reopened.TryRestoreFullThreadComposerStashEntry(unresolvedThread, choice.Id, choice.Token));
            var references = reopened.ReadReferencedComposerFiles();
            Assert.Contains(attachment.Hash, references); // The settled queue no longer owns it, but the stash does.
            Assert.DoesNotContain(orphan.Hash, references);
            reopened.QueuedFiles.Sweep(references, DateTimeOffset.UtcNow.AddDays(1));
            Assert.True(await reopened.QueuedFiles.VerifyAsync(attachment, token));
            Assert.False(reopened.QueuedFiles.Exists(orphan));
            var restored = Assert.IsType<StashedComposerDraft>(
                reopened.TryRestoreFullThreadComposerStashEntry(source, choice.Id, choice.Token));
            Assert.Equal(draftBody, restored.Body);
            Assert.Equal(anchor, restored.ReplyTurnId);
            Assert.Equal(attachment, Assert.Single(restored.Attachments));
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static async Task<ComposerQueueAttachment> Snapshot(SqliteOrchestrationEngine store, byte[] bytes,
        string name, CancellationToken token)
    {
        var attachment = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), name, "text/plain", bytes.Length);
        using var source = new MemoryStream(bytes);
        await store.QueuedFiles.SaveAsync(attachment, source, token);
        return attachment;
    }

    private static SqliteConnection OpenPrivateWriter(string db)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = db,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static async Task<(string Checkout, string Checkpoint, string Metadata)> CreateLinkedCheckout(DirectoryInfo fixture,
        CancellationToken token)
    {
        var repo = fixture.CreateSubdirectory("repository").FullName;
        await GitAt(fixture, repo, token, "init", "-b", "fixture");
        await GitAt(fixture, repo, token, "config", "user.name", "Local fixture");
        await GitAt(fixture, repo, token, "config", "user.email", "fixture@example.invalid");
        await GitAt(fixture, repo, token, "config", "commit.gpgsign", "false");
        await GitAt(fixture, repo, token, "config", "core.hooksPath", Path.Combine(fixture.FullName, "absent-hooks"));
        await File.WriteAllTextAsync(Path.Combine(repo, "tracked.txt"), "committed attachment bytes", token);
        await GitAt(fixture, repo, token, "add", "--", "tracked.txt");
        await GitAt(fixture, repo, token, "commit", "-m", "fixture checkpoint");
        var checkpoint = await GitAt(fixture, repo, token, "rev-parse", "HEAD");
        await GitAt(fixture, repo, token, "commit", "--allow-empty", "-m", "fixture tip");
        var target = Path.Combine(fixture.FullName, "linked");
        await GitAt(fixture, repo, token, "worktree", "add", "-b", "linked-fixture", "--", target);
        var checkout = await GitAt(fixture, target, token, "rev-parse", "--show-toplevel");
        return (checkout, checkpoint, await GitAt(fixture, checkout, token, "rev-parse", "--absolute-git-dir"));
    }

    private static async Task<string> GitAt(DirectoryInfo fixture, string directory, CancellationToken token, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(fixture.FullName, "absent-global-config");
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    private sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) Skip = "Requires POSIX Git checkout identity.";
        }
    }
}
