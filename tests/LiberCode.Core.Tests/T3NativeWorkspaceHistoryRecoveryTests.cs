using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeWorkspaceHistoryRecoveryTests
{
    [Fact]
    public void WorkspaceReopensImportedHistoryBesideUnreadableAndMismatchedRows()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-workspace-history-");
        try
        {
            var path = Path.Combine(folder.FullName, "workspace.sqlite");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var turn = new ChatTurnRecord("saved-turn", "Old question", "Old answer", "Codex", "model", "", "", [], []);
            var origin = new ImportedProviderConversation("fixture", "source-session", folder.FullName, "", "", turn.TurnId);
            var imported = new ThreadRecord("retained-history", "project", "Project", "P", "Imported history", "Local",
                ThreadStatus.Completed, "", model, RuntimeMode.Auto, InteractionMode.Default, false, false,
                [model.Driver], [turn]) { ImportedConversation = origin };
            string broken, mismatched;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                Assert.Equal(1, store.ImportProjectHistory("project", folder.FullName, new(), [imported]));
                broken = store.CreateThread("project", "Project", "Damaged thread", model).ThreadId;
                mismatched = store.CreateThread("project", "Project", "Mismatched thread", model).ThreadId;
            }

            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            raw.Open();
            using var sql = raw.CreateCommand();
            sql.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id;";
            var id = sql.Parameters.AddWithValue("$id", broken);
            var restorable = Assert.IsType<string>(sql.ExecuteScalar());
            id.Value = imported.ThreadId;
            var healthyJson = Assert.IsType<string>(sql.ExecuteScalar());
            const string malformed = "unreadable imported transcript";
            sql.CommandText = "UPDATE threads SET payload_json = $payload WHERE thread_id = $id;";
            var payload = sql.Parameters.AddWithValue("$payload", malformed);
            id.Value = broken;
            Assert.Equal(1, sql.ExecuteNonQuery());
            payload.Value = healthyJson;
            id.Value = mismatched;
            Assert.Equal(1, sql.ExecuteNonQuery());

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var valid = Assert.Single(reopened.ListThreads());
            Assert.Equal(imported.ThreadId, valid.ThreadId);
            Assert.Equal(origin, valid.ImportedConversation);
            var restoredTurn = Assert.Single(valid.Turns);
            Assert.Equal(turn.TurnId, restoredTurn.TurnId);
            Assert.Equal(turn.UserMessage, restoredTurn.UserMessage);
            Assert.Equal(turn.AssistantMarkdown, restoredTurn.AssistantMarkdown);
            Assert.Equal("thread.imported", Assert.Single(reopened.GetEvents(imported.ThreadId)).EventType);

            sql.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $id;";
            sql.Parameters.RemoveAt("$payload");
            id.Value = broken;
            Assert.Equal(malformed, sql.ExecuteScalar());
            id.Value = mismatched;
            Assert.Equal(healthyJson, sql.ExecuteScalar());
            id.Value = imported.ThreadId;
            Assert.Equal(healthyJson, sql.ExecuteScalar());

            sql.CommandText = "UPDATE threads SET payload_json = $payload WHERE thread_id = $id;";
            id.Value = imported.ThreadId;
            payload = sql.Parameters.AddWithValue("$payload", malformed);
            Assert.Equal(1, sql.ExecuteNonQuery());
            Assert.Throws<InvalidDataException>(() => reopened.ListThreads()); // Not an empty workspace.

            id.Value = broken;
            payload.Value = restorable;
            Assert.Equal(1, sql.ExecuteNonQuery());
            Assert.Equal(broken, Assert.Single(reopened.ListThreads()).ThreadId);
        }
        finally { folder.Delete(recursive: true); }
    }
}
