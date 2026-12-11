using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteDelegationRecoveryTests
{
    [Fact]
    public void RestoresDelegationDeliveryStatesWithoutChangingUnreadableRows()
    {
        using var directory = new TemporaryDirectory();
        var database = Path.Combine(directory.Path, "workspace.db");
        var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
        DelegatedTaskRecord delivered, pending;
        const string unreadable = "{";
        string misowned;
        using (var engine = new SqliteOrchestrationEngine(database))
        {
            var parent = engine.CreateThread("fixture", "Fixture", "Parent", selection);
            var now = DateTimeOffset.UnixEpoch;
            delivered = new("1-delivered", parent.ThreadId, null, "Delivered", selection,
                DelegationIsolation.Shared, null, DelegatedTaskState.Completed, "Saved result", now, now,
                WakeParent: true, WakeDelivered: true);
            pending = delivered with { TaskId = "4-pending", Title = "Pending", WakeDelivered = false };
            engine.WriteDelegatedTask(delivered);
            misowned = JsonSerializer.Serialize(delivered with { TaskId = "3-misowned", ParentThreadId = "unrelated" },
                DelegationJsonContext.Default.DelegatedTaskRecord);
            InsertFixture(database, "2-unreadable", parent.ThreadId, unreadable);
            InsertFixture(database, "3-misowned", parent.ThreadId, misowned);
            engine.WriteDelegatedTask(pending);
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        var before = reopened.GetEvents(delivered.ParentThreadId);
        using var coordinator = new DelegationCoordinator(reopened, (_, _) =>
            throw new InvalidOperationException("Recovery must not launch a provider."));
        Assert.Equal(delivered, coordinator.GetTask(delivered.TaskId));
        Assert.Equal(pending, coordinator.GetTask(pending.TaskId));
        Assert.Null(coordinator.GetTask("2-unreadable"));
        Assert.Null(coordinator.GetTask("3-misowned"));
        Assert.Equal(new[] { delivered.ParentThreadId }, coordinator.ParentsWithPendingResults());
        Assert.Equal(before.ToArray(), reopened.GetEvents(delivered.ParentThreadId).ToArray());

        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT payload_json FROM delegated_tasks WHERE task_id IN ('2-unreadable', '3-misowned') ORDER BY task_id;";
        using var reader = read.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(unreadable, reader.GetString(0));
        Assert.True(reader.Read());
        Assert.Equal(misowned, reader.GetString(0));
        Assert.False(reader.Read());
    }

    private static void InsertFixture(string database, string id, string parent, string payload)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO delegated_tasks(task_id, parent_id, payload_json) VALUES ($id, $parent, $payload);";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$parent", parent);
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-delegation-recovery-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
