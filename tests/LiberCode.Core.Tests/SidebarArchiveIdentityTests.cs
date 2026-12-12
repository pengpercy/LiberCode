using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarArchiveIdentityTests
{
    private static readonly ModelSelection Selection = new("fixture-codex", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void StaleUndoCannotRearchiveABAOrRecreateDeletedSettledConversation()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-archive-identity-");
        try
        {
            const string project = "scoped-project";
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using var a = new SqliteOrchestrationEngine(path);
            using var b = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var thread = a.CreateThread(project, "Project", "Settled conversation", Selection).ThreadId;
            var settledAt = DateTimeOffset.Parse("2026-04-21T11:38:00.0000000+05:30", CultureInfo.InvariantCulture);
            var settled = new ThreadUiState(false, true, false, null, true, null, null, null) { SettledAt = settledAt };
            var archive = settled with { IsArchived = true };
            a.WriteThreadUiStates([new(thread, settled)]);

            var first = Assert.IsType<string>(a.TryArchiveSidebarThreadUiState(thread, project, archive));
            Assert.Equal(first, ReadToken(path, thread));
            Assert.Null(b.TryArchiveSidebarThreadUiState(thread, project, archive));
            // Existing order/presentation writes may keep archived=true. They
            // must not revoke the exact offer or stamp a new archive.
            b.WriteThreadUiStates([new(thread, archive)]);
            Assert.Equal(first, ReadToken(path, thread));
            Assert.True(b.TryUndoSidebarThreadArchive(thread, project, archive, first));
            Assert.Equal(settled, b.ReadThreadUiStates()[thread]);
            Assert.Null(ReadToken(path, thread));

            // No click through our special sidebar writer: this generic state
            // change still has to own a fresh durable archive identity.
            b.WriteThreadUiStates([new(thread, archive)]);
            var second = Assert.IsType<string>(ReadToken(path, thread));
            Assert.NotEqual(first, second);
            Assert.Equal(archive, b.ReadThreadUiStates()[thread]);
            Assert.False(a.TryUndoSidebarThreadArchive(thread, project, archive, first));
            Assert.Equal(archive, b.ReadThreadUiStates()[thread]);
            Assert.False(a.TryUndoSidebarThreadArchive(thread, "different-project", archive, second));
            Assert.Equal(second, ReadToken(path, thread));

            b.DeleteThread(thread);
            Assert.False(a.TryUndoSidebarThreadArchive(thread, project, archive, second));
            Assert.Null(a.TryArchiveSidebarThreadUiState(thread, project, archive));
            Assert.Null(a.GetThread(thread));
            Assert.DoesNotContain(thread, a.ReadThreadUiStates().Keys);
            Assert.Null(ReadToken(path, thread));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void DesktopRepairsMissingArchiveTriggersEvenWhenAnAdditiveReceiptMatches()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-archive-identity-upgrade-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            using (var current = new SqliteOrchestrationEngine(path))
            {
                using var connection = Open(path);
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP TRIGGER sidebar_archive_token_insert;
                    DROP TRIGGER sidebar_archive_token_transition;
                    DROP TRIGGER sidebar_archive_token_delete;
                    DROP TABLE sidebar_thread_archive_tokens;
                    """;
                command.ExecuteNonQuery();
                command.CommandText = "PRAGMA schema_version;";
                var cookie = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                // A matching current receipt is insufficient if archive schema is incomplete.
                current.WriteSetting("storage.desktop-initialization", FormattableString.Invariant($"10:{cookie}"));
            }
            using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                Assert.Equal(0, CountTokenTables(path));
            using var desktop = new SqliteOrchestrationEngine(path);
            Assert.Equal(1, CountTokenTables(path));
            var thread = desktop.CreateThread("p", "Project", "fixture", Selection).ThreadId;
            var archived = new ThreadUiState(false, false, true, null, true, null, null, null);
            // Initial inserts by a general writer must also get a token.
            desktop.WriteThreadUiStates([new(thread, archived)]);
            Assert.Equal(32, Assert.IsType<string>(ReadToken(path, thread)).Length);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void DesktopUpgradesArchiveOnlyRevisionNineWithoutReplacingAnUndoTokenOrDraft()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-archive-review-upgrade-");
        try
        {
            const string project = "scoped-project";
            const string draft = "preserve this authored draft";
            var path = Path.Combine(directory.FullName, "workspace.sqlite");
            string thread;
            string token;
            var archived = new ThreadUiState(false, false, true, null, true, null, null, null);
            using (var archiveOnly = new SqliteOrchestrationEngine(path))
            {
                thread = archiveOnly.CreateThread(project, "Project", "Prior archive and draft", Selection).ThreadId;
                archiveOnly.WriteComposerDraft(thread, draft);
                token = Assert.IsType<string>(archiveOnly.TryArchiveSidebarThreadUiState(thread, project, archived));
                using var connection = Open(path);
                using var command = connection.CreateCommand();
                command.CommandText = """
                    DROP TRIGGER prune_composer_review_refs_on_edit;
                    DROP TRIGGER prune_composer_review_refs_on_clear;
                    DROP TABLE composer_review_draft_references;
                    """;
                command.ExecuteNonQuery();
                command.CommandText = "PRAGMA schema_version;";
                var cookie = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                // Standalone archive revision 9 has all archive objects and
                // a receipt matching its own cookie, but not review metadata.
                archiveOnly.WriteSetting("storage.desktop-initialization", FormattableString.Invariant($"9:{cookie}"));
            }
            using (var worker = SqliteOrchestrationEngine.OpenCurrentSchema(path))
            {
                Assert.Equal(0, CountReviewSchemaEntries(path));
                Assert.Equal(draft, worker.ReadComposerDraft(thread));
                Assert.Equal(token, ReadToken(path, thread));
            }

            using var desktop = new SqliteOrchestrationEngine(path);
            Assert.Equal(3, CountReviewSchemaEntries(path));
            Assert.Equal(1, CountTokenTables(path));
            Assert.Equal(draft, desktop.ReadComposerDraft(thread));
            Assert.Equal(token, ReadToken(path, thread));
            Assert.True(desktop.TryUndoSidebarThreadArchive(thread, project, archived, token));
            Assert.False(desktop.ReadThreadUiStates()[thread].IsArchived);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static int CountReviewSchemaEntries(string path)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_schema
            WHERE (type = 'table' AND name = 'composer_review_draft_references')
               OR (type = 'trigger' AND name IN ('prune_composer_review_refs_on_edit', 'prune_composer_review_refs_on_clear'));
            """;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        connection.Open();
        return connection;
    }

    private static string? ReadToken(string path, string threadId)
    {
        using var connection = Open(path);
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT token FROM sidebar_thread_archive_tokens WHERE thread_id = $thread;";
        query.Parameters.AddWithValue("$thread", threadId);
        return query.ExecuteScalar() as string;
    }

    private static int CountTokenTables(string path)
    {
        using var connection = Open(path);
        using var query = connection.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE type = 'table' AND name = 'sidebar_thread_archive_tokens';";
        return Convert.ToInt32(query.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
