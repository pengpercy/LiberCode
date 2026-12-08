using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadTagTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ReopenedTagsAreExactOrderedIsolatedAndDoNotRetitleOrTouchActivity()
    {
        using var fixture = new TagDatabase();
        string id, sibling;
        DateTimeOffset? updatedAt;
        using (var db = new SqliteOrchestrationEngine(fixture.Path))
        {
            var thread = db.CreateThread("a", "A", "Same title", Selection);
            id = thread.ThreadId;
            updatedAt = thread.LastActivityAt;
            sibling = db.CreateThread("b", "B", "Same title", Selection).ThreadId;
            Assert.Empty(db.ReadThreadTags(id));
            Assert.Equal(ThreadTagChange.Applied, db.SetThreadTag(id, "  Review ", true));
            Assert.Equal(ThreadTagChange.Applied, db.SetThreadTag(id, "review", true));
            Assert.Equal(ThreadTagChange.Unchanged, db.SetThreadTag(id, "Review", true));
            Assert.Equal(ThreadTagChange.Applied, db.SetThreadTag(id, "需要审核", true));
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        Assert.Equal(new[] { "Review", "review", "需要审核" }, reopened.ReadThreadTags(id));
        Assert.Empty(reopened.ReadThreadTags(sibling));
        var threadAfter = reopened.GetThread(id)!;
        Assert.Equal("Same title", threadAfter.Title);
        Assert.Equal(updatedAt, threadAfter.LastActivityAt);
        Assert.Empty(threadAfter.Turns);
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Equal(ThreadTagChange.Unchanged, reopened.SetThreadTag(id, "REVIEW", false));
        Assert.Equal(ThreadTagChange.Applied, reopened.SetThreadTag(id, " Review ", false));
        Assert.Equal(new[] { "review", "需要审核" }, reopened.ReadThreadTags(id));
    }

    [Fact]
    public void CatalogAndFilterUseExactLabelsAndStableThreadIdentities()
    {
        using var fixture = new TagDatabase();
        using var db = new SqliteOrchestrationEngine(fixture.Path);
        var first = db.CreateThread("a", "Same project", "Same title", Selection);
        var second = db.CreateThread("b", "Same project", "Same title", Selection);
        db.SetThreadTag(first.ThreadId, "Review", true);
        db.SetThreadTag(second.ThreadId, "review", true);
        db.SetThreadTag(second.ThreadId, "local 🧩", true);
        Assert.Equal(new[] { first.ThreadId }, db.ReadThreadIdsWithTag(" Review "));
        Assert.Equal(new[] { second.ThreadId }, db.ReadThreadIdsWithTag("review"));
        Assert.Empty(db.ReadThreadIdsWithTag("REVIEW"));
        Assert.Equal(new[] { "Review" }, db.ReadThreadTagsInScope(new HashSet<string> { first.ThreadId }));
        Assert.Equal(new[] { "local 🧩", "review" }, db.ReadThreadTagsInScope(new HashSet<string> { second.ThreadId }));
    }

    [Fact]
    public async Task ConcurrentInstancesKeepDistinctTagsAndAddingSameTagIsIdempotent()
    {
        using var fixture = new TagDatabase();
        using var first = new SqliteOrchestrationEngine(fixture.Path);
        using var second = new SqliteOrchestrationEngine(fixture.Path);
        var id = first.CreateThread("a", "A", "Topic", Selection).ThreadId;
        var changes = await Task.WhenAll(Task.Run(() => first.SetThreadTag(id, "one", true)),
            Task.Run(() => second.SetThreadTag(id, "two", true)));
        Assert.All(changes, change => Assert.Equal(ThreadTagChange.Applied, change));
        changes = await Task.WhenAll(Task.Run(() => first.SetThreadTag(id, "three", true)),
            Task.Run(() => second.SetThreadTag(id, "  three", true)));
        Assert.Contains(ThreadTagChange.Applied, changes);
        Assert.Contains(ThreadTagChange.Unchanged, changes);
        Assert.Equal(new[] { "one", "three", "two" }, first.ReadThreadTags(id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletingThreadOrProjectCleansPhysicalTagsAndOldCommandsCannotRecreateThem(bool project)
    {
        using var fixture = new TagDatabase();
        using var first = new SqliteOrchestrationEngine(fixture.Path);
        using var second = new SqliteOrchestrationEngine(fixture.Path);
        var id = first.CreateThread("a", "A", "Thread", Selection).ThreadId;
        var retained = first.CreateThread("b", "B", "Other", Selection).ThreadId;
        Assert.Equal(ThreadTagChange.Applied, first.SetThreadTag(id, "gone", true));
        Assert.Equal(ThreadTagChange.Applied, first.SetThreadTag(retained, "keep", true));

        if (project) first.DeleteProject("a"); else first.DeleteThread(id);

        Assert.Equal(ThreadTagChange.ThreadUnavailable, second.SetThreadTag(id, "stale", true));
        Assert.Equal(ThreadTagChange.ThreadUnavailable, second.SetThreadTag(id, "gone", false));
        Assert.Empty(second.ReadThreadTags(id));
        Assert.Equal(new[] { "keep" }, second.ReadThreadTags(retained));
        using var conn = new SqliteConnection($"Data Source={fixture.Path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM thread_tags;";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public void OpeningExistingDatabaseInstallsTagSchemaWithoutModifyingItsThreads()
    {
        using var fixture = new TagDatabase();
        string id;
        using (var old = new SqliteOrchestrationEngine(fixture.Path))
            id = old.CreateThread("a", "A", "Old conversation", Selection).ThreadId;
        using (var conn = new SqliteConnection($"Data Source={fixture.Path}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DROP TRIGGER cleanup_deleted_thread_tags; DROP TABLE thread_tags;";
            cmd.ExecuteNonQuery();
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        Assert.Equal("Old conversation", reopened.GetThread(id)!.Title);
        Assert.Empty(reopened.ReadThreadTags(id));
        Assert.Equal(ThreadTagChange.Applied, reopened.SetThreadTag(id, "new", true));
        Assert.Equal(new[] { "new" }, reopened.ReadThreadTags(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("a\tb")]
    [InlineData("a\rb")]
    [InlineData("a\nb")]
    [InlineData("a\u0000b")]
    [InlineData("a\u0085b")]
    [InlineData("a\u2028b")]
    [InlineData("a\u2029b")]
    public void RejectsEmptyControlAndMultilineValues(string? tag) =>
        Assert.Null(SqliteOrchestrationEngine.NormalizeThreadTag(tag));

    [Fact]
    public void LengthCheckAfterTrimSupportsWholeSupplementaryCharacters()
    {
        var exact = string.Concat(Enumerable.Repeat("🧩", 32));
        Assert.Equal(exact, SqliteOrchestrationEngine.NormalizeThreadTag(" " + exact + " "));
        Assert.Null(SqliteOrchestrationEngine.NormalizeThreadTag(exact + "x"));
        Assert.Null(SqliteOrchestrationEngine.NormalizeThreadTag("\uD800"));
    }

    private sealed class TagDatabase : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("libercode-thread-tags-").FullName;
        public string Path => System.IO.Path.Combine(_directory, "workspace.sqlite");
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
