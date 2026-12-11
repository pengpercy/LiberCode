using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteTurnSettlementTests
{
    [Fact]
    public void ReplayingADirectSettledRunReturnsItsOriginalTurnWithoutRepublishingHistory()
    {
        var root = Directory.CreateTempSubdirectory("libercode-direct-settlement-");
        try
        {
            var database = Path.Combine(root.FullName, "workspace.db");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var execution = new TurnExecutionInfo(model, null, null, ApplicationRunId: "run:direct-fixture");
            string threadId;
            ChatTurnRecord original;
            OrchestrationEvent[] before;
            using (var store = new SqliteOrchestrationEngine(database))
            {
                threadId = store.CreateThread("p", "Fixture", "Direct conversation", model).ThreadId;
                original = store.AppendTurn(threadId, "Original question", "originalreceiptneedle", model, execution: execution);
                before = store.GetEvents(threadId).ToArray();
            }

            using var reopened = new SqliteOrchestrationEngine(database);
            var replay = reopened.AppendTurn(threadId, "Retry", "laterpayloadneedle", model, execution: execution);
            Assert.Equal(original.TurnId, replay.TurnId);
            Assert.Equal(original.AssistantMarkdown, replay.AssistantMarkdown);
            Assert.Equal(before, reopened.GetEvents(threadId).ToArray());
            Assert.Single(reopened.GetThread(threadId)!.Turns);
            Assert.Empty(reopened.SearchThreads("laterpayloadneedle"));
            Assert.Equal(threadId, Assert.Single(reopened.SearchThreads("originalreceiptneedle")).ThreadId);

            // An inherited application run belongs to the source, not a
            // locally settled run in the child. A distinct application run
            // in the original conversation must also still be accepted.
            var fork = reopened.ForkThread(threadId, "Fork", original.TurnId);
            var localFork = reopened.AppendTurn(fork.ThreadId, "Fork question", "Fork reply", model, execution: execution);
            Assert.Equal(2, reopened.GetThread(fork.ThreadId)!.Turns.Count);
            Assert.NotEqual(original.TurnId, localFork.TurnId);
            var next = reopened.AppendTurn(threadId, "Next question", "Next reply", model,
                execution: execution with { ApplicationRunId = "run:next-fixture" });
            Assert.NotEqual(original.TurnId, next.TurnId);
            Assert.Equal(2, reopened.GetThread(threadId)!.Turns.Count);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ConfirmedReplyAndReceiptRollBackTogetherAndRetryCommitsExactlyOnce()
    {
        var root = Directory.CreateTempSubdirectory("libercode-turn-settlement-");
        try
        {
            var database = Path.Combine(root.FullName, "workspace.db");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            const string runId = "delivery:confirmed-fixture";
            const string prompt = "Please verify the fixture";
            const string reply = "Confirmed settlementfixture";
            var confirmed = DateTimeOffset.UnixEpoch.AddSeconds(17);
            var startedSaving = confirmed.AddSeconds(5);
            var execution = new TurnExecutionInfo(selection, null, null, DeliveryRunId: runId,
                ProviderCompletedAt: confirmed, LocalSettlementStartedAt: startedSaving);
            var work = new TurnWorkLog("1970-01-01T00:00:00Z", 17_000, [], reply);
            string targetId;

            using (var engine = new SqliteOrchestrationEngine(database))
            {
                var source = engine.CreateThread("p", "Fixture", "Source", selection);
                var target = engine.CreateThread("p", "Fixture", "Target", selection);
                targetId = target.ThreadId;
                var mailbox = new ThreadMailbox(engine);
                mailbox.Accept(new(runId, "message:confirmed", source.ThreadId, source.Title, targetId, prompt,
                    selection, target.RuntimeMode, target.InteractionMode, false, "queued", ThreadStatus.Queued, 1));
                Assert.True(mailbox.TryStart(runId));
                mailbox.SetStatus(runId, ThreadStatus.Running);

                // FAIL intentionally leaves the statement's previous database
                // changes in the transaction until AppendTurn rolls it all back.
                Execute(database, """
                    CREATE TRIGGER fail_terminal_receipt AFTER UPDATE ON thread_deliveries BEGIN
                        SELECT RAISE(FAIL, 'fixture rejects updated receipt');
                    END;
                    """);
                var failure = Assert.Throws<SqliteException>(() =>
                    engine.AppendTurn(targetId, prompt, reply, selection, execution: execution, workLog: work));
                Assert.Contains("fixture rejects updated receipt", failure.Message);
                Assert.Equal(ThreadStatus.Running, mailbox.Get(runId)!.Status);
                Assert.Empty(engine.GetThread(targetId)!.Turns);
                Assert.Empty(engine.SearchThreads("settlementfixture"));
                Assert.DoesNotContain(engine.GetEvents(targetId), row => row.EventType == "turn.completed");
                Execute(database, "DROP TRIGGER fail_terminal_receipt;");
            }

            // Simulate retry of the same captured provider payload after opening the
            // database again. The test never starts or reconnects a provider.
            using var reopened = new SqliteOrchestrationEngine(database);
            var recoveredMailbox = new ThreadMailbox(reopened);
            Assert.Equal(ThreadStatus.Interrupted, recoveredMailbox.Get(runId)!.Status);
            using var otherWriter = new SqliteOrchestrationEngine(database);
            var retries = await Task.WhenAll(new[] { reopened, otherWriter }.Select(engine => Task.Run(() =>
                engine.AppendTurn(targetId, prompt, reply, selection, execution: execution, workLog: work))));

            var committed = Assert.Single(reopened.GetThread(targetId)!.Turns);
            Assert.All(retries, result => Assert.Equal(committed.TurnId, result.TurnId));
            Assert.Equal(reply, committed.AssistantMarkdown);
            Assert.Equal(confirmed, committed.Execution!.ProviderCompletedAt);
            Assert.Equal(startedSaving, committed.Execution.LocalSettlementStartedAt);
            Assert.Equal(work.DurationMilliseconds, committed.WorkLog!.DurationMilliseconds);
            Assert.Equal(ThreadStatus.Completed, recoveredMailbox.Get(runId)!.Status);
            Assert.Single(reopened.GetEvents(targetId), row => row.EventType == "turn.completed");
            Assert.Equal(targetId, Assert.Single(reopened.SearchThreads("settlementfixture")).ThreadId);

            // Re-acknowledging a committed run never rewrites its durable payload.
            var replay = otherWriter.AppendTurn(targetId, prompt, "not the committed reply", selection, execution: execution);
            Assert.Equal(committed.TurnId, replay.TurnId);
            Assert.Equal(reply, replay.AssistantMarkdown);
            Assert.Single(reopened.GetThread(targetId)!.Turns);
            Assert.Single(reopened.GetEvents(targetId), row => row.EventType == "turn.completed");
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExactPostCommitReceiptReplayAfterReopenDoesNotReemitOrRecountCompletedEvent()
    {
        var root = Directory.CreateTempSubdirectory("libercode-turn-receipt-replay-");
        try
        {
            var database = Path.Combine(root.FullName, "workspace.db");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            const string runId = "delivery:durable-fixture";
            const string prompt = "Original request";
            const string reply = "Original confirmed reply";
            const int duration = 321;
            var execution = new TurnExecutionInfo(model, null, null, DeliveryRunId: runId,
                ProviderCompletedAt: DateTimeOffset.UnixEpoch.AddSeconds(2),
                LocalSettlementStartedAt: DateTimeOffset.UnixEpoch.AddSeconds(3));
            var workLog = new TurnWorkLog("1970-01-01T00:00:00Z", duration, [], reply);
            ChatTurnRecord Deliver(SqliteOrchestrationEngine store, string threadId) =>
                store.AppendTurn(threadId, prompt, reply, model, execution: execution, workLog: workLog);

            string targetId;
            OrchestrationEvent[] before;
            ChatTurnRecord committed;
            using (var engine = new SqliteOrchestrationEngine(database))
            {
                var source = engine.CreateThread("p", "Fixture", "Source", model);
                var target = engine.CreateThread("p", "Fixture", "Target", model);
                targetId = target.ThreadId;
                var mailbox = new ThreadMailbox(engine);
                mailbox.Accept(new(runId, "message:durable", source.ThreadId, source.Title, targetId, prompt,
                    model, target.RuntimeMode, target.InteractionMode, false, "queued", ThreadStatus.Queued, 1));
                Assert.True(mailbox.TryStart(runId));
                mailbox.SetStatus(runId, ThreadStatus.Running);

                committed = Deliver(engine, targetId);
                before = engine.GetEvents(targetId).ToArray();
                var completed = Assert.Single(before, item => item.EventType == "turn.completed");
                using var payload = System.Text.Json.JsonDocument.Parse(completed.PayloadJson);
                Assert.Equal(committed.TurnId, payload.RootElement.GetProperty("turnId").GetString());
                Assert.Equal(reply, payload.RootElement.GetProperty("assistantMarkdown").GetString());
                Assert.Equal(new LocalUsageSummary(1, 1, duration), engine.ReadLocalUsage());
            }

            // This tripwire also detects an attempted re-emit that a later
            // rollback or upsert could otherwise hide from event-count checks.
            Execute(database, """
                CREATE TRIGGER detect_reemitted_completion BEFORE INSERT ON events
                WHEN NEW.event_type = 'turn.completed' BEGIN
                    SELECT RAISE(FAIL, 'a committed receipt cannot re-emit its completion');
                END;
                """);

            using var reopened = new SqliteOrchestrationEngine(database);
            var returned = Deliver(reopened, targetId);
            Assert.Equal(committed.TurnId, returned.TurnId);
            Assert.Equal(reply, returned.AssistantMarkdown);
            Assert.Equal(execution.ProviderCompletedAt, returned.Execution!.ProviderCompletedAt);
            Assert.Equal((long?)duration, returned.WorkLog!.DurationMilliseconds);
            Assert.Equal(committed.TurnId, Assert.Single(reopened.GetThread(targetId)!.Turns).TurnId);
            Assert.Equal(ThreadStatus.Completed, new ThreadMailbox(reopened).Get(runId)!.Status);
            Assert.Equal(before, reopened.GetEvents(targetId).ToArray());
            Assert.Equal(new LocalUsageSummary(1, 1, duration), reopened.ReadLocalUsage());
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Execute(string database, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
