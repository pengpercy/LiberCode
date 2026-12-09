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
