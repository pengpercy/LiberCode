using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeThreadSearchProjectionTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Theory]
    [InlineData(230, "🇧🇩")]
    [InlineData(228, "👨‍👩‍👧")]
    [InlineData(230, "👍🏽")]
    public void PersistedSearchSnippetDoesNotRenderAnIncompleteGrapheme(int filler, string grapheme)
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-grapheme-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var id = store.CreateThread("local", "Local", "Fixture", Selection).ThreadId;
            var text = "needle" + new string('a', filler);
            var turn = store.AppendTurn(id, "Fixture prompt", text + grapheme + " remainder", Selection);
            var result = Assert.Single(new ThreadSearchQuery("needle").FindMessages(store.GetThread(id)!));
            Assert.Equal(turn.TurnId, result.TurnId);
            Assert.Equal(text + "…", result.Snippet);
            Assert.Single(new ThreadSearchQuery("needle").HighlightSpans(result.Snippet));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void LegacyNativeCitationIndexProjectsVisibleFileNamesWithoutRewritingUnrelatedRows()
    {
        var root = Directory.CreateTempSubdirectory("libercode-file-citation-backfill-");
        try
        {
            var path = Path.Combine(root.FullName, "workspace.db");
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            const string source = """See :codex-file-citation{path="file:///legacydirectoryneedle/r%C3%A9sum%C3%A9.md"}.""";
            const string unrelatedIndex = "untouched-index-sentinel";
            string citedId, unrelatedId, literalId;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                citedId = store.CreateThread("p", "Fixture", "Citation fixture", model).ThreadId;
                unrelatedId = store.CreateThread("p", "Fixture", "Unrelated fixture", model).ThreadId;
                literalId = store.CreateThread("p", "Fixture", "Literal fixture", model).ThreadId;
                store.AppendTurn(citedId, "Read the note", source, model);
                store.AppendTurn(unrelatedId, "Read another note", "This note has no file links.", model);
                store.AppendTurn(literalId, source, "This was pasted as text.", model);
            }

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var sql = connection.CreateCommand();
            sql.CommandText = """
                UPDATE threads_fts SET content=$legacy WHERE thread_id=$cited;
                UPDATE threads_fts SET content=$unrelatedIndex WHERE thread_id=$unrelated;
                DELETE FROM app_settings WHERE key='search.visible-native-file-citations-v1';
                """;
            sql.Parameters.AddWithValue("$legacy", "Read the note\n" + source);
            sql.Parameters.AddWithValue("$cited", citedId);
            sql.Parameters.AddWithValue("$unrelatedIndex", unrelatedIndex);
            sql.Parameters.AddWithValue("$unrelated", unrelatedId);
            sql.ExecuteNonQuery();

            var beforeCited = IndexEntry(citedId);
            var beforeUnrelated = IndexEntry(unrelatedId);
            var beforeLiteral = IndexEntry(literalId);
            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Equal(citedId, Assert.Single(reopened.SearchThreads("résumé")).ThreadId);
            Assert.Equal(literalId, Assert.Single(reopened.SearchThreads("legacydirectoryneedle")).ThreadId);
            Assert.Equal(source, Assert.Single(reopened.GetThread(citedId)!.Turns).AssistantMarkdown);
            Assert.Equal(beforeCited.Id, IndexEntry(citedId).Id);
            Assert.Equal(unrelatedIndex, beforeUnrelated.Content);
            Assert.Equal(beforeUnrelated, IndexEntry(unrelatedId));
            Assert.Equal(beforeLiteral, IndexEntry(literalId));
            Assert.Equal("1", reopened.ReadSetting("search.visible-native-file-citations-v1"));

            (long Id, string Content) IndexEntry(string threadId)
            {
                using var read = connection.CreateCommand();
                read.CommandText = "SELECT rowid, content FROM threads_fts WHERE thread_id = $id;";
                read.Parameters.AddWithValue("$id", threadId);
                using var row = read.ExecuteReader();
                Assert.True(row.Read());
                return (row.GetInt64(0), row.GetString(1));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void PersistedMessageProjectionMatchesLinkLabelsNotTheirDestinations()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-labels-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var labeled = store.CreateThread("local", "Local", "Label", Selection);
            var address = store.CreateThread("local", "Local", "Address", Selection);
            var turn = store.AppendTurn(labeled.ThreadId, "Fixture prompt", "See [the heron plan](https://example.invalid/a) now.", Selection);
            store.AppendTurn(address.ThreadId, "Read [this](https://heron.example.invalid/b).", "", Selection);

            var query = new ThreadSearchQuery("heron");
            var hit = Assert.Single(store.ListThreads().SelectMany(row => query.FindMessages(row)));
            Assert.Equal(turn.TurnId, hit.TurnId);
            Assert.Equal("See the heron plan now.", hit.Snippet);
            Assert.False(hit.IsUser);
            Assert.Empty(query.FindMessages(store.GetThread(address.ThreadId)!));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void DurableSearchOmitsHiddenWakeInputsAndUnfinishedAnswersAcrossStartupBackfill()
    {
        var root = Directory.CreateTempSubdirectory("libercode-visible-search-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string id;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                id = store.CreateThread("local", "Local", "Transcript fixture", Selection).ThreadId;
                store.AppendTurn(id, "legacyvisibleword", "rawadapterword", Selection,
                    workLog: new("00:00", null, [], "answerword"));
                store.AppendTurn(id, "syntheticwakeword", "visibledeliveryword", Selection,
                    execution: new(Selection, null, null, IsAgentWake: true));
                store.AppendTurn(id, "visiblepromptword", "unfinishedanswerword", Selection,
                    execution: new(Selection, null, null, Status: ThreadStatus.Running));

                Assert.Empty(store.SearchThreads("syntheticwakeword"));
                Assert.Empty(store.SearchThreads("unfinishedanswerword"));
                Assert.Empty(store.SearchThreads("rawadapterword"));
            }

            // Simulate an existing index created by the old projection; the
            // durable transcript stays exactly as it was written by the app.
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                using var edit = connection.CreateCommand();
                edit.CommandText = """
                    UPDATE threads_fts
                    SET content = 'syntheticwakeword unfinishedanswerword rawadapterword'
                    WHERE thread_id = $id;
                    DELETE FROM app_settings WHERE key IN ('search.visible-transcript-index-v1','search.visible-transcript-index-v2','search.visible-transcript-index-v3');
                    """;
                edit.Parameters.AddWithValue("$id", id);
                Assert.True(edit.ExecuteNonQuery() > 0);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Empty(reopened.SearchThreads("syntheticwakeword"));
            Assert.Empty(reopened.SearchThreads("unfinishedanswerword"));
            Assert.Empty(reopened.SearchThreads("rawadapterword"));
            foreach (var word in new[] { "legacyvisibleword", "answerword", "visiblepromptword", "visibledeliveryword" })
                Assert.Equal(id, Assert.Single(reopened.SearchThreads(word)).ThreadId);
            var transcript = reopened.GetThread(id)!;
            Assert.Equal("syntheticwakeword", transcript.Turns[1].UserMessage);
            Assert.Empty(new ThreadSearchQuery("unfinishedanswerword").FindMessages(transcript));
            reopened.DeleteThread(id);
            Assert.Empty(reopened.SearchThreads("answerword"));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void SidebarAttachmentHitsUseDisplayedIndicesAndDeduplicatedImageIdentity()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-attachment-index-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var id = store.CreateThread("local", "Local", "Fixture", Selection).ThreadId;
            var picture = new MessageAttachment("uniquephoto.png", "image/png", Path.Combine(root.FullName, "owned.png"));
            var document = new MessageAttachment("notes.pdf", "application/pdf", Path.Combine(root.FullName, "notes.pdf"));
            var crop = new MessageAttachment("separatecrop.png", "image/png", Path.Combine(root.FullName, "crop.png"));
            var turn = store.AppendTurn(id, "Fixture prompt", "Text only", Selection,
                attachments: [picture, picture with { }, document, crop]);

            var saved = store.GetThread(id)!;
            Assert.Equal(4, Assert.Single(saved.Turns).Attachments!.Count);
            var hit = Assert.Single(new ThreadSearchQuery("separatecrop").FindMessages(saved));
            Assert.Equal(turn.TurnId, hit.TurnId);
            Assert.Equal(2, hit.AttachmentIndex);
            var image = Assert.Single(new ThreadSearchQuery("uniquephoto").FindMessages(saved));
            Assert.Equal(0, image.AttachmentIndex);
            Assert.Equal(1, Assert.Single(new ThreadSearchQuery("notes.pdf").FindMessages(saved)).AttachmentIndex);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void DurableSearchIndexesRenderedAssistantLinksAndVisibleCodeButNotHiddenDestinations()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-markdown-ftx-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string id;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                id = store.CreateThread("local", "Local", "Fixture", Selection).ThreadId;
                store.AppendTurn(id, "Fixture prompt", "See [visiblelabel](https://example.invalid/hiddenpath).",
                    Selection);
                store.AppendTurn(id, "Another fixture prompt", "```text\n[example](literalcodepath)\n```", Selection);

                Assert.Equal(id, Assert.Single(store.SearchThreads("visiblelabel")).ThreadId);
                Assert.Equal(id, Assert.Single(store.SearchThreads("literalcodepath")).ThreadId);
                Assert.Empty(store.SearchThreads("hiddenpath"));
            }

            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false }.ToString()))
            {
                connection.Open();
                using var edit = connection.CreateCommand();
                edit.CommandText = """
                    UPDATE threads_fts SET content = 'hiddenpath' WHERE thread_id = $id;
                    DELETE FROM app_settings WHERE key IN ('search.visible-transcript-index-v1','search.visible-transcript-index-v2','search.visible-transcript-index-v3');
                    """;
                edit.Parameters.AddWithValue("$id", id);
                edit.ExecuteNonQuery();
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Empty(reopened.SearchThreads("hiddenpath"));
            Assert.Equal(id, Assert.Single(reopened.SearchThreads("literalcodepath")).ThreadId);
            Assert.Equal(id, Assert.Single(reopened.SearchThreads("visiblelabel")).ThreadId);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void SqliteSearchReadsCommittedIndexWhileIndependentWriterHoldsTransaction()
    {
        var root = Directory.CreateTempSubdirectory("libercode-search-reader-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var id = store.CreateThread("local", "Local", "Fixture", Selection).ThreadId;
            store.AppendTurn(id, "Fixture prompt", "Original searchable content.", Selection);

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false, DefaultTimeout = 2 }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE threads_fts SET content = 'uncommittedfixture' WHERE thread_id = $id";
            update.Parameters.AddWithValue("$id", id);
            Assert.True(update.ExecuteNonQuery() > 0);

            Assert.Equal(id, Assert.Single(store.SearchThreads("searchable")).ThreadId);
            Assert.Empty(store.SearchThreads("uncommittedfixture"));
            transaction.Rollback();
            Assert.Equal(id, Assert.Single(store.SearchThreads("searchable")).ThreadId);
        }
        finally { root.Delete(recursive: true); }
    }
}
