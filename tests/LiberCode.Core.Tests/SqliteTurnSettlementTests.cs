using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteTurnSettlementTests
{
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

    private static void Execute(string database, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
