using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteThreadSearchTests
{
    [Fact]
    public void TopMatchesPreserveLegacyOrderingAndShortCircuitBeforeLoadingTranscripts()
    {
        var root = Directory.CreateTempSubdirectory("libercode-fts-equivalence-");
        try
        {
            var path = Path.Combine(root.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var threads = Enumerable.Range(0, 60).Select(index => new ThreadRecord(
                "thread-" + index.ToString("D2", CultureInfo.InvariantCulture), "project", "Fixture", "F",
                index == 0 ? "commonbaseline unique title" : "commonbaseline",
                "fixture", ThreadStatus.Completed, "", selection, RuntimeMode.Auto, InteractionMode.Default,
                index == 0, false, [selection.Driver],
                [new("turn", index is 0 or 1 ? "Release notes" : "Unrelated prompt",
                    "A saved transcript payload", "Codex", "fixture", "", "", [], [])])).ToArray();
            Assert.Equal(60, store.ImportProjectHistory("project", root.FullName, new(), threads));

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            connection.Open();
            using var fixture = connection.CreateCommand();
            // Both duplicate FTS occurrences and tied times straddling the cap must
            // preserve the prior result order and count. Orphan hits must not take slots.
            fixture.CommandText = """
                UPDATE threads SET updated_at = CASE WHEN thread_id = 'thread-58'
                    THEN '2026-08-24T10:05:00.0000000+00:00' ELSE '2026-08-24T10:00:00.0000000+00:00' END;
                INSERT INTO threads_fts(rowid, thread_id, title, content)
                VALUES (0, 'orphan', 'commonbaseline', ''), (-1, 'thread-00', 'commonbaseline', '');
                """;
            fixture.ExecuteNonQuery();

            foreach (var query in new[] { "commonbaseline", "  uniqu  ", "release not", "release \"not", "NOT commonbaseline", "no-match" })
            {
                var expected = ReadLegacyIds(connection, query);
                var actual = store.SearchThreads(query);
                Assert.Equal(expected, actual.Select(thread => thread.ThreadId));
            }

            var broad = store.SearchThreads("commonbaseline");
            Assert.Equal(50, broad.Count);
            Assert.Equal("thread-58", broad[0].ThreadId);
            Assert.Equal(2, broad.Count(thread => thread.ThreadId == "thread-00"));
            Assert.Equal("A saved transcript payload", Assert.Single(broad[0].Turns).AssistantMarkdown);
            Assert.Equal(DateTimeOffset.Parse("2026-08-24T10:05:00Z", CultureInfo.InvariantCulture), broad[0].LastActivityAt);
            Assert.Equal(store.ListThreads().Select(thread => thread.ThreadId),
                store.SearchThreads(" \t").Select(thread => thread.ThreadId));
        }
        finally { root.Delete(recursive: true); }
    }

    private static IReadOnlyList<string> ReadLegacyIds(SqliteConnection connection, string query)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.payload_json, t.updated_at
            FROM threads_fts f
            JOIN threads t ON t.thread_id = f.thread_id
            WHERE threads_fts MATCH $q
            ORDER BY t.updated_at DESC
            LIMIT 50;
            """;
        var token = query.Replace("\"", "\"\"").Trim();
        command.Parameters.AddWithValue("$q", $"\"{token}\"*");
        using var reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            using var payload = System.Text.Json.JsonDocument.Parse(reader.GetString(0));
            ids.Add(payload.RootElement.GetProperty("threadId").GetString()!);
        }
        return ids;
    }
}
