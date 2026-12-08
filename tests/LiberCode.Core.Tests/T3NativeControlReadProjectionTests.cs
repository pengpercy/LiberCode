using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeControlReadProjectionTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ExactThreadAndSidebarMetadataReadsDoNotHydrateOtherCorruptTranscript()
    {
        var root = Directory.CreateTempSubdirectory("libercode-control-reads-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string id, other;
            var state = new ThreadUiState(false, false, false, null, false, 23, "fixture-branch", null);
            using (var store = new SqliteOrchestrationEngine(path))
            {
                id = store.CreateThread("local", "Local", "Exact title", Selection).ThreadId;
                other = store.CreateThread("local", "Local", "Other", Selection).ThreadId;
                store.WriteThreadUiStates([new(id, state)]);
                using var sql = Open(path);
                using var corrupt = sql.CreateCommand();
                corrupt.CommandText = "UPDATE threads SET payload_json = 'unreadable-fixture' WHERE thread_id = $id";
                corrupt.Parameters.AddWithValue("$id", other);
                Assert.Equal(1, corrupt.ExecuteNonQuery());
            }

            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var target = reader.GetThread(id)!;
            Assert.Equal("Exact title", target.Title);
            Assert.Equal(Selection, target.Selection);
            Assert.Equal("thread.created", Assert.Single(reader.GetEvents(id)).EventType);
            Assert.Equal(state, reader.ReadThreadUiStates()[id]);
            Assert.Null(reader.GetThread("thread:absent"));
            Assert.Empty(reader.GetEvents("thread:absent"));
            using var raw = Open(path);
            using var unchanged = raw.CreateCommand();
            unchanged.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id";
            unchanged.Parameters.AddWithValue("$id", other);
            Assert.Equal("unreadable-fixture", unchanged.ExecuteScalar());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void RepeatedSnoozeAndSettlementReadsEmitNoEventsAndNeverRewritePreferences()
    {
        var root = Directory.CreateTempSubdirectory("libercode-control-snooze-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string parkedId, settledId;
            var at = new DateTimeOffset(2090, 1, 2, 12, 0, 0, TimeSpan.Zero);
            var parked = new ThreadUiState(false, false, false, at, true, 5, null, null);
            var settled = parked with { IsSettled = true, SnoozedUntil = null, SettledAt = at.AddMinutes(-30) };
            using (var store = new SqliteOrchestrationEngine(path))
            {
                parkedId = store.CreateThread("local", "Local", "Parked", Selection).ThreadId;
                settledId = store.CreateThread("local", "Local", "Settled", Selection).ThreadId;
                store.AppendTurn(parkedId, "Synthetic prompt", "Synthetic completion", Selection);
                store.WriteThreadUiStates([new(parkedId, parked), new(settledId, settled)]);
            }

            using var sqlite = Open(path);
            using var guards = sqlite.CreateCommand();
            guards.CommandText = """
                CREATE TRIGGER fixture_no_ui_change BEFORE UPDATE ON thread_ui_state
                BEGIN SELECT RAISE(FAIL, 'read must not update sidebar preferences'); END;
                CREATE TRIGGER fixture_no_ui_insert BEFORE INSERT ON thread_ui_state
                BEGIN SELECT RAISE(FAIL, 'read must not create sidebar preferences'); END;
                CREATE TRIGGER fixture_no_ui_delete BEFORE DELETE ON thread_ui_state
                BEGIN SELECT RAISE(FAIL, 'read must not delete sidebar preferences'); END;
                CREATE TRIGGER fixture_no_new_event BEFORE INSERT ON events
                BEGIN SELECT RAISE(FAIL, 'read must not append events'); END;
                """;
            guards.ExecuteNonQuery();

            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var completion = Assert.Single(observer.GetEvents(parkedId), item => item.EventType == "turn.completed");
            for (var index = 0; index < 2; index++)
            {
                Assert.Equal(ThreadStatus.Completed, observer.GetThread(parkedId)!.Status);
                var saved = observer.ReadThreadUiStates();
                Assert.Equal(parked, saved[parkedId]);
                Assert.Equal(settled, saved[settledId]);
                Assert.Equal(completion, Assert.Single(observer.GetEvents(parkedId), item => item.EventType == "turn.completed"));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static SqliteConnection Open(string path)
    {
        var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        sql.Open();
        return sql;
    }
}
