using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeProjectionStoreTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void LocalDelegatedStatusUpdateDoesNotAdvanceSqlOrderingOrLastActivity()
    {
        var root = Directory.CreateTempSubdirectory("libercode-projection-order-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(path);
            var parent = db.CreateThread("local", "Local", "Parent", Selection);
            var child = db.CreateThread("local", "Local", "Child", Selection);
            var newer = db.CreateThread("local", "Local", "Newer", Selection);
            var task = new DelegatedTaskRecord("task:fixture", parent.ThreadId, child.ThreadId, "fixture", Selection,
                DelegationIsolation.Shared, null, DelegatedTaskState.Running, null, DateTimeOffset.UnixEpoch, null);
            var before = OrderStamp(path, child.ThreadId);

            db.WriteDelegatedTask(task);
            using var observer = new SqliteOrchestrationEngine(path);
            Assert.Equal(ThreadStatus.Running, observer.GetThread(child.ThreadId)!.Status);
            Assert.Equal(child.LastActivityAt, observer.GetThread(child.ThreadId)!.LastActivityAt);
            Assert.Equal(before, OrderStamp(path, child.ThreadId));
            Assert.Equal(newer.ThreadId, observer.ListThreads()[0].ThreadId);

            db.AppendTurn(child.ThreadId, "fixture", "reply fixture", Selection);
            Assert.NotEqual(before, OrderStamp(path, child.ThreadId));
            Assert.Equal(child.ThreadId, observer.ListThreads()[0].ThreadId);
            Assert.Equal(parent.LastActivityAt, observer.GetThread(parent.ThreadId)!.LastActivityAt);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ThreadReaderShowsCommittedRowUntilIndependentWriterCommits()
    {
        var root = Directory.CreateTempSubdirectory("libercode-projection-reader-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(path);
            var target = db.CreateThread("local", "Local", "Committed title", Selection);
            var other = db.CreateThread("local", "Local", "Other title", Selection);
            db.AppendTurn(target.ThreadId, "Committed prompt", "Committed answer", Selection);
            using var observer = new SqliteOrchestrationEngine(path);
            using var writer = Open(path);
            using var transaction = writer.BeginTransaction();
            using var update = writer.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE threads SET
                    title = 'Updated title',
                    payload_json = json_set(payload_json, '$.title', 'Updated title',
                        '$.turns[0].userMessage', 'Updated prompt')
                WHERE thread_id = $id
                """;
            update.Parameters.AddWithValue("$id", target.ThreadId);
            Assert.Equal(1, update.ExecuteNonQuery());

            var before = observer.GetThread(target.ThreadId)!;
            Assert.Equal("Committed title", before.Title);
            Assert.Equal("Committed prompt", Assert.Single(before.Turns).UserMessage);
            transaction.Commit();

            var after = observer.GetThread(target.ThreadId)!;
            Assert.Equal("Updated title", after.Title);
            Assert.Equal("Updated prompt", Assert.Single(after.Turns).UserMessage);
            Assert.Equal("Other title", observer.GetThread(other.ThreadId)!.Title);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ForkRetainsOnlyItsCopiedHistoryWhenSourceThenReceivesMoreTurns()
    {
        var root = Directory.CreateTempSubdirectory("libercode-projection-fork-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(path);
            var source = db.CreateThread("local", "Local", "Source", Selection);
            var first = db.AppendTurn(source.ThreadId, "First prompt", "First answer", Selection);
            db.AppendTurn(source.ThreadId, "Second prompt", "Second answer", Selection);
            var fork = db.ForkThread(source.ThreadId, "First turn fork", first.TurnId);
            db.AppendTurn(source.ThreadId, "Later prompt", "Later answer", Selection);

            using var observer = new SqliteOrchestrationEngine(path);
            var copied = Assert.Single(observer.GetThread(fork.ThreadId)!.Turns);
            Assert.NotEqual(first.TurnId, copied.TurnId);
            Assert.Equal(first.UserMessage, copied.UserMessage);
            Assert.Equal(first.AssistantMarkdown, copied.AssistantMarkdown);
            Assert.Equal(3, observer.GetThread(source.ThreadId)!.Turns.Count);
        }
        finally { root.Delete(recursive: true); }
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static string OrderStamp(string path, string id)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT updated_at FROM threads WHERE thread_id = $id";
        command.Parameters.AddWithValue("$id", id);
        return Assert.IsType<string>(command.ExecuteScalar());
    }
}
