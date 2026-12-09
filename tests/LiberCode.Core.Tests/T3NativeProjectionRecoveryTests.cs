using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeProjectionRecoveryTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ReopenedExactAndActiveReceiptsDoNotReadUnrelatedBrokenHistory()
    {
        var root = Directory.CreateTempSubdirectory("libercode-recovery-receipts-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            ThreadDelivery queued, running, completed;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                var sender = store.CreateThread("local", "Local", "Source", Selection);
                var active = store.CreateThread("local", "Local", "Active", Selection);
                var settled = store.CreateThread("local", "Local", "Settled", Selection);
                queued = Receipt("queued", active.ThreadId, ThreadStatus.Queued, 1);
                running = Receipt("running", active.ThreadId, ThreadStatus.Running, 2);
                completed = Receipt("completed", settled.ThreadId, ThreadStatus.Completed, 3);
                foreach (var item in new[] { queued, running, completed })
                    Assert.Equal(item, store.MutateThreadDelivery(item.RunId, _ => item));

                using var sql = Open(path);
                Change(sql, "UPDATE threads SET payload_json = 'broken-history' WHERE thread_id = $id", settled.ThreadId);

                ThreadDelivery Receipt(string label, string target, ThreadStatus status, long order) =>
                    new($"run:{label}", $"message:{label}", sender.ThreadId, sender.Title, target, $"Fixture {label}",
                        Selection, active.RuntimeMode, active.InteractionMode, false, "queued", status, order);
            }

            // The storage read is not a mailbox startup: it must not terminalize,
            // claim, dispatch, or otherwise execute the persisted receipts.
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Equal(new[] { queued, running }, reopened.ReadActiveThreadDeliveries());
            Assert.Equal(running, reopened.ReadLatestThreadDelivery(queued.ThreadId));
            Assert.Equal(completed, reopened.ReadThreadDelivery(completed.RunId));
            Assert.Null(reopened.ReadThreadDelivery("run:missing"));
            Assert.Null(reopened.ReadLatestThreadDelivery("thread:missing"));
            Assert.Equal(new[] { queued, running }, reopened.ReadActiveThreadDeliveries());
            using var underlying = Open(path);
            Assert.Equal("broken-history", Read(underlying, "SELECT payload_json FROM threads WHERE thread_id = $id", completed.ThreadId));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReadAfterReopenSkipsCorruptAndMismatchedQueuedRowsWithoutChangingThem()
    {
        var root = Directory.CreateTempSubdirectory("libercode-recovery-fallback-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            StoredComposerPrompt first, last, corrupt, wrongOwner;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                var owner = store.CreateThread("local", "Local", "Owner", Selection);
                var other = store.CreateThread("local", "Local", "Other", Selection);
                first = Prompt("First", 1);
                corrupt = Prompt("Corrupt", 2);
                wrongOwner = Prompt("Wrong owner", 3);
                last = Prompt("Last", 4);
                foreach (var row in new[] { first, corrupt, wrongOwner, last })
                    Assert.True(store.TryQueueComposerPrompt(row, promote: false));
                using var sql = Open(path);
                Change(sql, "UPDATE composer_queue SET payload_json = 'invalid-json' WHERE prompt_id = $id", corrupt.Id.ToString("N"));
                using var mismatch = sql.CreateCommand();
                mismatch.CommandText = "UPDATE composer_queue SET payload_json = json_set(payload_json, '$.ThreadId', $other) WHERE prompt_id = $id";
                mismatch.Parameters.AddWithValue("$other", other.ThreadId);
                mismatch.Parameters.AddWithValue("$id", wrongOwner.Id.ToString("N"));
                Assert.Equal(1, mismatch.ExecuteNonQuery());

                StoredComposerPrompt Prompt(string text, long order) =>
                    new(Guid.NewGuid(), owner.ThreadId, text, Selection, null, null, order);
            }

            using var raw = Open(path);
            const string select = "SELECT payload_json FROM composer_queue WHERE prompt_id = $id";
            var badJsonId = corrupt.Id.ToString("N");
            var mismatchId = wrongOwner.Id.ToString("N");
            var originalMismatch = Read(raw, select, mismatchId);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            for (var iteration = 0; iteration < 2; iteration++)
            {
                var recovered = reopened.ReadComposerQueue();
                Assert.Equal(new[] { first.Id, last.Id }, recovered.Select(row => row.Id));
                Assert.All(recovered, row => { Assert.Equal(first.ThreadId, row.ThreadId); Assert.False(row.Claimed); });
            }
            Assert.Equal("invalid-json", Read(raw, select, badJsonId));
            Assert.Equal(originalMismatch, Read(raw, select, mismatchId));
        }
        finally { root.Delete(recursive: true); }
    }

    private static SqliteConnection Open(string path)
    {
        var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        sql.Open();
        return sql;
    }

    private static void Change(SqliteConnection sql, string statement, string id)
    {
        using var cmd = sql.CreateCommand();
        cmd.CommandText = statement;
        cmd.Parameters.AddWithValue("$id", id);
        Assert.Equal(1, cmd.ExecuteNonQuery());
    }

    private static string Read(SqliteConnection sql, string statement, string id)
    {
        using var cmd = sql.CreateCommand();
        cmd.CommandText = statement;
        cmd.Parameters.AddWithValue("$id", id);
        return Assert.IsType<string>(cmd.ExecuteScalar());
    }
}
