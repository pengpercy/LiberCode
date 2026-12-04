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
            using var engine = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "store.db"));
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

            var attempts = 0;
            var committed = await TurnSettlementWrite.PersistAsync(() =>
            {
                if (++attempts == 1)
                {
                    Assert.Equal(ThreadStatus.Running, mailbox.Get(receipt)!.Status);
                    Assert.Empty(engine.GetThread(target.ThreadId)!.Turns);
                    Assert.Equal(new LocalUsageSummary(0, 0, 0), engine.ReadLocalUsage());
                    throw new SqliteException("fixture injects pre-commit busy", 5);
                }
                return engine.AppendTurn(target.ThreadId, prompt, response, selection, execution: execution, workLog: log);
            }, providerConfirmed: true);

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
