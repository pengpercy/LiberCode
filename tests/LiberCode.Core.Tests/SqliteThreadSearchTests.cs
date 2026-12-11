using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SqliteThreadSearchTests
{
    [Fact]
    public void NativeFileCitationSearchUsesVisibleLabelsAndKeepsTheStoredTranscript()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-file-citations-");
        try
        {
            var path = Path.Combine(root.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(path);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var cited = store.CreateThread("local", "Fixture", "Citation fixture", model);
            var ordinary = store.CreateThread("local", "Fixture", "Ordinary fixture", model);
            var malformed = store.CreateThread("local", "Fixture", "Malformed fixture", model);
            const string markdown = """Read :codex-file-citation{path="file:///directorysecretneedle/r%C3%A9sum%C3%A9.md" line_range_start="7"} before continuing.""";
            const string invalid = """Literal :codex-file-citation{path="malformedcitationneedle""";
            var turn = store.AppendTurn(cited.ThreadId, "Locate the notes", markdown, model);
            store.AppendTurn(ordinary.ThreadId, "Describe the fixture", "plaincitationneedle", model);
            store.AppendTurn(malformed.ThreadId, "Describe the fixture", invalid, model);
            using var reopened = new SqliteOrchestrationEngine(path);

            var hit = Assert.Single(reopened.SearchThreads("résumé"));
            Assert.Equal(cited.ThreadId, hit.ThreadId);
            var match = Assert.Single(new ThreadSearchQuery("résumé").FindMessages(hit));
            Assert.Equal(turn.TurnId, match.TurnId);
            Assert.False(match.IsUser);
            Assert.Contains("résumé.md", match.Snippet);
            Assert.DoesNotContain("directorysecretneedle", match.Snippet);
            Assert.Empty(reopened.SearchThreads("directorysecretneedle"));
            Assert.Empty(new ThreadSearchQuery("directorysecretneedle").FindMessages(hit));
            Assert.Equal(markdown, Assert.Single(reopened.GetThread(cited.ThreadId)!.Turns).AssistantMarkdown);
            Assert.Equal(ordinary.ThreadId, Assert.Single(reopened.SearchThreads("plaincitationneedle")).ThreadId);
            Assert.Equal(malformed.ThreadId, Assert.Single(reopened.SearchThreads("malformedcitationneedle")).ThreadId);
            Assert.Equal(invalid, Assert.Single(reopened.GetThread(malformed.ThreadId)!.Turns).AssistantMarkdown);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CorruptSearchRowsDoNotHideOlderValidThreadsAndReturnWhenRestored()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-corruption-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            using var store = new SqliteOrchestrationEngine(path);
            var valid = store.CreateThread("local", "Local", "Valid thread", model);
            store.AppendTurn(valid.ThreadId, "recoveryneedle", "visible reply", model);
            var repairable = store.CreateThread("local", "Local", "Repairable thread", model);
            store.AppendTurn(repairable.ThreadId, "recoveryneedle", "original answer", model);
            var saved = store.GetThread(repairable.ThreadId)!;

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    UPDATE threads SET payload_json = '{not json', updated_at = '2040' WHERE thread_id = $repairId;
                    WITH RECURSIVE rows(n) AS (VALUES(1) UNION ALL SELECT n + 1 FROM rows WHERE n < 55)
                    INSERT INTO threads(thread_id, project_id, title, updated_at, payload_json)
                    SELECT 'damaged:' || n, 'local', 'Corrupt fixture', '2041', '{not json' FROM rows;
                    INSERT INTO threads_fts(thread_id, title, content)
                    SELECT thread_id, title, 'recoveryneedle' FROM threads WHERE thread_id LIKE 'damaged:%';
                    """;
                command.Parameters.AddWithValue("$repairId", repairable.ThreadId);
                command.ExecuteNonQuery();
            }
            Assert.Equal(valid.ThreadId, Assert.Single(store.SearchThreads("recoveryneedle")).ThreadId);

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE threads SET payload_json = $payload WHERE thread_id = $id;";
                command.Parameters.AddWithValue("$id", repairable.ThreadId);
                command.Parameters.AddWithValue("$payload", System.Text.Json.JsonSerializer.Serialize(
                    saved, LiberCodeJsonContext.Default.ThreadRecord));
                Assert.Equal(1, command.ExecuteNonQuery());
            }
            store.AppendTurn(repairable.ThreadId, "restoredneedle", "new visible answer", model);
            Assert.Equal(repairable.ThreadId, Assert.Single(store.SearchThreads("restoredneedle")).ThreadId);
            Assert.Equal(2, store.SearchThreads("recoveryneedle").Count);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void TopMatchesDeduplicateBeforeCapAndKeepActivityAndFtsTieOrderingAcrossReopen()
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
            // Duplicate index matches and orphan rows must not take slots.
            // Timestamps tie on both sides of the result cap.
            fixture.CommandText = """
                UPDATE threads SET updated_at = CASE WHEN thread_id = 'thread-58'
                    THEN '2026-08-24T10:05:00.0000000+00:00' ELSE '2026-08-24T10:00:00.0000000+00:00' END;
                INSERT INTO threads_fts(rowid, thread_id, title, content)
                VALUES (0, 'orphan', 'commonbaseline', ''), (-1, 'thread-00', 'commonbaseline', '');
                """;
            fixture.ExecuteNonQuery();

            foreach (var query in new[] { "commonbaseline", "  uniqu  ", "release not", "release \"not", "NOT commonbaseline", "no-match" })
            {
                var expected = ReadUniqueLegacyOrder(connection, query);
                var actual = store.SearchThreads(query);
                Assert.Equal(expected, actual.Select(thread => thread.ThreadId));
            }

            var broad = store.SearchThreads("commonbaseline");
            Assert.Equal(50, broad.Count);
            Assert.Equal("thread-58", broad[0].ThreadId);
            Assert.Single(broad, thread => thread.ThreadId == "thread-00");
            Assert.Equal(50, broad.Select(thread => thread.ThreadId).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("thread-48", broad[^1].ThreadId);

            using var reopened = new SqliteOrchestrationEngine(path);
            var ordered = broad.Select(thread => thread.ThreadId).ToArray();
            Assert.Equal(ordered, reopened.SearchThreads("commonbaseline").Select(thread => thread.ThreadId));
            Assert.Equal(ordered, reopened.SearchThreads("commonbaseline").Select(thread => thread.ThreadId));
            Assert.Equal("A saved transcript payload", Assert.Single(broad[0].Turns).AssistantMarkdown);
            Assert.Equal(DateTimeOffset.Parse("2026-08-24T10:05:00Z", CultureInfo.InvariantCulture), broad[0].LastActivityAt);
            Assert.Equal(store.ListThreads().Select(thread => thread.ThreadId),
                store.SearchThreads(" \t").Select(thread => thread.ThreadId));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("“cafe menu”")]
    [InlineData("\"café menu\"")]
    [InlineData("\"cafe\u0301 menu\"")]
    public void QuotedSearchAndHighlightsUseWholeSourcePhrasesInPersistedThreads(string input)
    {
        var root = Directory.CreateTempSubdirectory("libercode-unicode-search-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "workspace.db"));
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            const string phrase = "cafe\u0301 menu";
            var exact = store.CreateThread("project", "Fixture", $"CAFÉ menus | {phrase} | café after menu", model);
            var other = store.CreateThread("project", "Fixture", "Cafe menus", model);
            var match = store.AppendTurn(exact.ThreadId, "Unrelated prompt", $"Open {phrase} now.", model);
            store.AppendTurn(other.ThreadId, "Try cafe\u0301 menus", "The cafe is after the menu.", model);
            store.AppendTurn(other.ThreadId, "Nothing else", "That menu belongs to the cafe.", model);
            var query = new ThreadSearchQuery(input);
            var records = store.ListThreads();
            var rows = records.Select(thread => new ThreadSearchEntry(thread, thread.Title, "Fixture", null, null)).ToArray();

            var ranked = Assert.Single(query.RankMetadata(rows));
            Assert.Equal(exact.ThreadId, ranked.Entry.Thread.ThreadId);
            var shown = ranked.Text;
            var span = Assert.Single(query.HighlightSpans(shown));
            Assert.Equal(phrase, shown.Substring(span.Start, span.Length));
            Assert.Equal(shown.IndexOf(phrase, StringComparison.Ordinal), span.Start);

            var result = Assert.Single(records.SelectMany(thread => query.FindMessages(thread)));
            Assert.Equal(match.TurnId, result.TurnId);
            Assert.False(result.IsUser);
            var snippetSpan = Assert.Single(query.HighlightSpans(result.Snippet));
            Assert.Equal(phrase, result.Snippet.Substring(snippetSpan.Start, snippetSpan.Length));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void HighlightPreservesDecomposedAccentAndDoesNotTreatItAsAWordBoundary()
    {
        const string source = "cafe\u0301teria then cafe\u0301";
        var exact = Assert.Single(new ThreadSearchQuery("\"café\"").HighlightSpans(source));
        Assert.Equal(16, exact.Start);
        Assert.Equal("cafe\u0301", source.Substring(exact.Start, exact.Length));

        var loose = new ThreadSearchQuery("cafe").HighlightSpans(source);
        Assert.Equal(new[] { new SearchSpan(0, 5), new SearchSpan(16, 5) }, loose);
    }

    private static IReadOnlyList<string> ReadUniqueLegacyOrder(SqliteConnection connection, string query)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.payload_json, t.updated_at
            FROM threads_fts f
            JOIN threads t ON t.thread_id = f.thread_id
            WHERE threads_fts MATCH $q
            ORDER BY t.updated_at DESC, f.rowid;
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
        return ids.Distinct(StringComparer.Ordinal).Take(50).ToArray();
    }
}
