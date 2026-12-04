using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TurnSettlementWriteTests
{
    [Fact]
    public async Task RecoverableContentionRetriesSameConfirmedReceiptAndCountsOneCompletedTurn()
    {
        var root = Directory.CreateTempSubdirectory("lc-confirmed-retry-");
        try
        {
            var dbPath = Path.Combine(root.FullName, "store.db");
            using var engine = new SqliteOrchestrationEngine(dbPath) { SettlementCommandTimeoutSeconds = 1 };
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var sender = engine.CreateThread("p", "Fixture", "Sender", selection);
            var target = engine.CreateThread("p", "Fixture", "Target", selection);
            const string receipt = "delivery:confirmed-retry", prompt = "Review fixture", response = "Verified fixture.";
            var providerTime = DateTimeOffset.UtcNow;
            var saveTime = providerTime.AddSeconds(2);
            const int duration = 101;
            var execution = new TurnExecutionInfo(selection, null, null, DeliveryRunId: receipt,
                ProviderCompletedAt: providerTime, LocalSettlementStartedAt: saveTime);
            var log = new TurnWorkLog(providerTime.ToString("O"), duration, [], response);
            var mailbox = new ThreadMailbox(engine);
            mailbox.Accept(new(receipt, "message:fixture-retry", sender.ThreadId, sender.Title, target.ThreadId,
                prompt, selection, target.RuntimeMode, target.InteractionMode, false, "queued", ThreadStatus.Queued, 1));
            Assert.True(mailbox.TryStart(receipt));
            mailbox.SetStatus(receipt, ThreadStatus.Running);

            using var blocker = OpenIndependentConnection(dbPath);
            using var writeLock = blocker.BeginTransaction(deferred: false);
            var attempts = 0;
            int? firstError = null;
            var committed = await TurnSettlementWrite.PersistAsync(() =>
            {
                attempts++;
                try
                {
                    return engine.AppendTurn(target.ThreadId, prompt, response, selection, execution: execution, workLog: log);
                }
                catch (SqliteException exception) when (attempts == 1)
                {
                    // Keep the competing writer until the actual append fails, not for a guessed delay.
                    firstError = exception.SqliteErrorCode;
                    writeLock.Rollback();
                    Assert.Equal(ThreadStatus.Running, mailbox.Get(receipt)!.Status);
                    Assert.Empty(engine.GetThread(target.ThreadId)!.Turns);
                    Assert.Equal(new LocalUsageSummary(0, 0, 0), engine.ReadLocalUsage());
                    throw;
                }
            }, providerConfirmed: true);

            Assert.True(firstError is 5 or 6);
            Assert.Equal(2, attempts);
            Assert.Equal(ThreadStatus.Completed, mailbox.Get(receipt)!.Status);
            Assert.Equal(receipt, committed.Execution!.DeliveryRunId);
            Assert.Equal(response, committed.AssistantMarkdown);
            Assert.Equal(providerTime, committed.Execution.ProviderCompletedAt);
            Assert.Equal(saveTime, committed.Execution.LocalSettlementStartedAt);
            var replay = engine.AppendTurn(target.ThreadId, prompt, "must not replace result", selection,
                execution: execution, workLog: log);
            Assert.Equal(committed.TurnId, replay.TurnId);
            Assert.Equal(committed.TurnId, Assert.Single(engine.GetThread(target.ThreadId)!.Turns).TurnId);
            Assert.Single(engine.GetEvents(target.ThreadId), item => item.EventType == "turn.completed");
            Assert.Equal(new LocalUsageSummary(1, 1, duration), engine.ReadLocalUsage());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task PersistentWriteLockStopsAfterTwoAttemptsWithoutSavingAReply()
    {
        var root = Directory.CreateTempSubdirectory("lc-settlement-lock-");
        try
        {
            var dbPath = Path.Combine(root.FullName, "store.db");
            using var engine = new SqliteOrchestrationEngine(dbPath) { SettlementCommandTimeoutSeconds = 1 };
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var target = engine.CreateThread("p", "Fixture", "Target", selection);
            var timestamp = DateTimeOffset.UtcNow;
            var execution = new TurnExecutionInfo(selection, null, null,
                ProviderCompletedAt: timestamp, LocalSettlementStartedAt: timestamp);
            using var blocker = OpenIndependentConnection(dbPath);
            using var writeLock = blocker.BeginTransaction(deferred: false);

            var attempts = 0;
            var failure = await Assert.ThrowsAsync<SqliteException>(() => TurnSettlementWrite.PersistAsync(() =>
            {
                attempts++;
                return engine.AppendTurn(target.ThreadId, "fixture", "must not save", selection, execution: execution);
            }, providerConfirmed: true));

            Assert.Equal(2, attempts);
            Assert.True(failure.SqliteErrorCode is 5 or 6);
            writeLock.Rollback();
            Assert.Empty(engine.GetThread(target.ThreadId)!.Turns);
            Assert.DoesNotContain(engine.GetEvents(target.ThreadId), item => item.EventType == "turn.completed");
        }
        finally { root.Delete(recursive: true); }
    }

    private static SqliteConnection OpenIndependentConnection(string dbPath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    [Theory]
    [InlineData(true, 5, 2)]
    [InlineData(true, 6, 2)]
    [InlineData(true, 19, 1)]
    [InlineData(false, 5, 1)]
    public async Task RetryQuiescesAfterOneAttemptAndDoesNotRetryUnconfirmedOrNonTransientFailures(
        bool confirmed, int code, int expectedAttempts)
    {
        var attempts = 0;
        var failure = await Assert.ThrowsAsync<SqliteException>(() => TurnSettlementWrite.PersistAsync<int>(() =>
        {
            attempts++;
            throw new SqliteException("fixture settlement write error", code);
        }, providerConfirmed: confirmed));
        Assert.Equal(code, failure.SqliteErrorCode);
        Assert.Equal(expectedAttempts, attempts);
    }
}
