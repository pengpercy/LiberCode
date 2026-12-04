using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerStashTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void ReopensMostRecentInSameConversationAndNeverOverwritesExistingDraft()
    {
        using var fixture = new StashDatabase();
        string thread, other;
        using (var store = new SqliteOrchestrationEngine(fixture.Path))
        {
            thread = store.CreateThread("project", "Project", "First", Selection).ThreadId;
            other = store.CreateThread("project", "Project", "Second", Selection).ThreadId;
            foreach (var text in new[] { "first", "  second\n  indented\n" })
            {
                store.WriteComposerDraft(thread, text);
                Assert.True(store.TryStashComposerDraft(thread, text));
                Assert.Null(store.ReadComposerDraft(thread));
            }
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        Assert.Null(reopened.TryRestoreStashedComposerDraft(other));
        reopened.WriteComposerDraft(thread, "already editing");
        Assert.Null(reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Equal("already editing", reopened.ReadComposerDraft(thread));
        reopened.WriteComposerDraft(thread, "");
        Assert.Equal("  second\n  indented\n", reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Equal("  second\n  indented\n", reopened.ReadComposerDraft(thread));
        Assert.Null(reopened.TryRestoreStashedComposerDraft(thread));
        reopened.WriteComposerDraft(thread, "");
        Assert.Equal("first", reopened.TryRestoreStashedComposerDraft(thread));
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Empty(reopened.GetThread(thread)!.Turns);
    }

    [Fact]
    public void StaleBodyRichDraftAndFullStashDoNotLoseCurrentText()
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("project", "Project", "First", Selection).ThreadId;
        store.WriteComposerDraft(id, "text", replyTurnId: "turn");
        Assert.False(store.TryStashComposerDraft(id, "text"));
        store.WriteComposerDraft(id, "text", attachments: [new(new string('A', 64), "test.txt", "text/plain", 6)]);
        Assert.False(store.TryStashComposerDraft(id, "text"));
        store.WriteComposerDraft(id, "edited");
        Assert.False(store.TryStashComposerDraft(id, "text"));
        Assert.Equal("edited", store.ReadComposerDraft(id));

        for (var i = 0; i < SqliteOrchestrationEngine.ComposerStashLimit; i++)
        {
            store.WriteComposerDraft(id, i.ToString());
            Assert.True(store.TryStashComposerDraft(id, i.ToString()));
        }
        store.WriteComposerDraft(id, "keep it");
        Assert.False(store.TryStashComposerDraft(id, "keep it"));
        Assert.Equal("keep it", store.ReadComposerDraft(id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingTheConversationOrProjectCleansItsStash(bool deleteProject)
    {
        using var fixture = new StashDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("project", "Project", "First", Selection).ThreadId;
        store.WriteComposerDraft(id, "do not retain");
        Assert.True(store.TryStashComposerDraft(id, "do not retain"));
        if (deleteProject) store.DeleteProject("project"); else store.DeleteThread(id);

        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={fixture.Path}");
        conn.Open();
        using var command = conn.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM composer_stash;";
        Assert.Equal(0L, command.ExecuteScalar());
        Assert.Null(store.TryRestoreStashedComposerDraft(id));
    }

    private sealed class StashDatabase : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("libercode-stash-").FullName;
        public string Path => System.IO.Path.Combine(_dir, "stash.db");
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_dir, recursive: true);
        }
    }
}
