using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeFoundationPersistenceTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void AppendFailureDoesNotLeaveTurnOrEventAndLaterAppendStillCommits()
    {
        var root = Directory.CreateTempSubdirectory("libercode-foundation-atomic-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var writer = new SqliteOrchestrationEngine(path);
            using var observer = new SqliteOrchestrationEngine(path);
            var threadId = writer.CreateThread("fixture", "Fixture", "Atomic", Selection).ThreadId;
            var before = observer.GetEvents(threadId).ToArray();
            using var sql = Open(path);
            Execute(sql, """
                CREATE TRIGGER force_fixture_event_failure AFTER INSERT ON events
                WHEN NEW.event_type = 'turn.completed' BEGIN
                    SELECT RAISE(FAIL, 'fixture event failure');
                END;
                """);
            Assert.Contains("fixture event failure", Assert.Throws<SqliteException>(() =>
                writer.AppendTurn(threadId, "Rejected prompt", "rejectedfixture", Selection)).Message);

            Assert.Equal(before, observer.GetEvents(threadId).ToArray());
            Assert.Empty(observer.GetThread(threadId)!.Turns);
            Assert.Empty(observer.SearchThreads("rejectedfixture"));

            Execute(sql, "DROP TRIGGER force_fixture_event_failure;");
            var turn = writer.AppendTurn(threadId, "Accepted prompt", "acceptedfixture", Selection);
            var completed = Assert.Single(observer.GetEvents(threadId), item => item.EventType == "turn.completed");
            Assert.True(completed.Sequence > Assert.Single(before).Sequence);
            Assert.Equal(turn.TurnId, Assert.Single(observer.GetThread(threadId)!.Turns).TurnId);
            Assert.Equal(threadId, Assert.Single(observer.SearchThreads("acceptedfixture")).ThreadId);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReopenedEventJournalKeepsOverHundredEventsOrderedAndScoped()
    {
        var root = Directory.CreateTempSubdirectory("libercode-foundation-order-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string target, other;
            using (var writer = new SqliteOrchestrationEngine(path))
            {
                target = writer.CreateThread("fixture", "Fixture", "Main", Selection).ThreadId;
                other = writer.CreateThread("fixture", "Fixture", "Other", Selection).ThreadId;
                for (var index = 0; index <= 100; index++)
                {
                    writer.AppendTurn(target, $"Prompt {index}", $"Reply {index}", Selection);
                    if (index % 25 == 0)
                        writer.AppendTurn(other, "Other prompt", $"Other reply {index}", Selection);
                }
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            var events = reopened.GetEvents(target);
            var otherEvents = reopened.GetEvents(other);
            Assert.Equal(102, events.Count);
            Assert.Equal(6, otherEvents.Count);
            Assert.All(events, item => Assert.Equal(target, item.ThreadId));
            Assert.All(otherEvents, item => Assert.Equal(other, item.ThreadId));
            var ordered = events.Select(item => item.Sequence).ToArray();
            Assert.Equal(ordered.Distinct().Order().ToArray(), ordered);
            Assert.Empty(ordered.Intersect(otherEvents.Select(item => item.Sequence)));
            var persistedTurns = reopened.GetThread(target)!.Turns;
            Assert.Equal(Enumerable.Range(0, 101).Select(index => $"Prompt {index}"),
                persistedTurns.Select(turn => turn.UserMessage));
            var persistedEventTurnIds = events.Skip(1).Select(item =>
            {
                using var json = System.Text.Json.JsonDocument.Parse(item.PayloadJson);
                return json.RootElement.GetProperty("turnId").GetString();
            });
            Assert.Equal(persistedTurns.Select(turn => turn.TurnId), persistedEventTurnIds);

            using var sql = Open(path);
            using var plan = sql.CreateCommand();
            plan.CommandText = """
                EXPLAIN QUERY PLAN SELECT sequence, thread_id, event_type, occurred_at, payload_json
                FROM events WHERE thread_id = $id ORDER BY sequence ASC;
                """;
            plan.Parameters.AddWithValue("$id", target);
            using var rows = plan.ExecuteReader();
            Assert.True(rows.Read());
            Assert.Contains("SEARCH events USING INDEX idx_events_thread_seq", rows.GetString(3));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExistingLocalReadersSeeCommittedStateEvenWhileWriterHoldsDatabase()
    {
        var root = Directory.CreateTempSubdirectory("libercode-foundation-read-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var threadId = store.CreateThread("fixture", "Fixture", "Committed", Selection).ThreadId;
            using var sql = Open(path);
            using var transaction = sql.BeginTransaction(deferred: false);
            using var update = sql.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE threads SET title = 'Uncommitted',
                    payload_json = json_set(payload_json, '$.title', 'Uncommitted') WHERE thread_id = $id;
                """;
            update.Parameters.AddWithValue("$id", threadId);
            Assert.Equal(1, update.ExecuteNonQuery());
            Assert.Equal("Committed", Assert.Single(store.ListThreads()).Title);
            Assert.Equal("thread.created", Assert.Single(store.GetEvents(threadId)).EventType);
            transaction.Rollback();
            Assert.Equal("Committed", Assert.Single(store.ListThreads()).Title);
        }
        finally { root.Delete(recursive: true); }
    }

    private static SqliteConnection Open(string path)
    {
        var sql = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, DefaultTimeout = 2
        }.ToString());
        sql.Open();
        return sql;
    }

    private static void Execute(SqliteConnection connection, string statement)
    {
        using var command = connection.CreateCommand();
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }
}
