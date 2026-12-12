using System.Globalization;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // Archive identity is independent of settled/retention timestamps. The
    // triggers cover the generic state writer and archived inserts from older
    // clients, not just an action initiated by the sidebar.
    private const string SidebarArchiveIdentitySchema = """
        CREATE TABLE IF NOT EXISTS sidebar_thread_archive_tokens (
            thread_id TEXT PRIMARY KEY,
            token TEXT NOT NULL
        );
        CREATE TRIGGER IF NOT EXISTS sidebar_archive_token_insert AFTER INSERT ON thread_ui_state
        WHEN NEW.is_archived = 1
        BEGIN
            INSERT INTO sidebar_thread_archive_tokens (thread_id, token)
                VALUES (NEW.thread_id, lower(hex(randomblob(16))))
            ON CONFLICT(thread_id) DO UPDATE SET token = excluded.token;
        END;
        CREATE TRIGGER IF NOT EXISTS sidebar_archive_token_transition AFTER UPDATE OF is_archived ON thread_ui_state
        WHEN OLD.is_archived IS NOT NEW.is_archived
        BEGIN
            DELETE FROM sidebar_thread_archive_tokens WHERE thread_id = NEW.thread_id;
            INSERT INTO sidebar_thread_archive_tokens (thread_id, token)
                SELECT NEW.thread_id, lower(hex(randomblob(16))) WHERE NEW.is_archived = 1;
        END;
        CREATE TRIGGER IF NOT EXISTS sidebar_archive_token_delete AFTER DELETE ON thread_ui_state
        BEGIN
            DELETE FROM sidebar_thread_archive_tokens WHERE thread_id = OLD.thread_id;
        END;
        """;

    public string? TryArchiveSidebarThreadUiState(string threadId, string projectId, ThreadUiState archived)
    {
        if (!archived.IsArchived) return null;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            // Take durable ownership of exactly our own 0→1 transition. A
            // read after committing could instead pick up another window's token.
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 1;
            command.CommandText = """
                SELECT COALESCE(u.is_archived, 0)
                FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                WHERE t.thread_id = $id AND t.project_id = $project;
                """;
            command.Parameters.AddWithValue("$id", threadId);
            command.Parameters.AddWithValue("$project", projectId);
            if (command.ExecuteScalar() is not long prior || prior != 0) return null;
            WriteThreadUiState(connection, transaction, threadId, archived);

            command.CommandText = "SELECT token FROM sidebar_thread_archive_tokens WHERE thread_id = $id;";
            if (command.ExecuteScalar() is not string { Length: 32 } token) return null;
            transaction.Commit();
            return token;
        }
    }

    public bool TryUndoSidebarThreadArchive(string threadId, string projectId, ThreadUiState expected, string archiveToken)
    {
        if (!expected.IsArchived || archiveToken.Length != 32) return false;
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandTimeout = 1;
            // Undo changes only archive state. A deleted, relocated, independently
            // modified, or rearchived row cannot be changed by a stale offer.
            command.CommandText = """
                UPDATE thread_ui_state
                   SET is_archived = 0, settled_at = CASE WHEN is_settled THEN settled_at END
                 WHERE thread_id = $id AND is_archived = 1
                   AND EXISTS (SELECT 1 FROM threads WHERE thread_id = $id AND project_id = $project)
                   AND EXISTS (SELECT 1 FROM sidebar_thread_archive_tokens WHERE thread_id = $id AND token = $token)
                   AND is_pinned = $pinned AND is_settled = $settled AND auto_settle = $auto
                   AND snoozed_until IS $snooze AND sort_index IS $sort AND branch IS $branch
                   AND worktree_path IS $worktree AND settled_at IS $settledAt;
                """;
            command.Parameters.AddWithValue("$id", threadId);
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$token", archiveToken);
            command.Parameters.AddWithValue("$pinned", expected.IsPinned);
            command.Parameters.AddWithValue("$settled", expected.IsSettled);
            command.Parameters.AddWithValue("$auto", expected.AutoSettleEnabled);
            command.Parameters.AddWithValue("$snooze", (object?)expected.SnoozedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
            command.Parameters.AddWithValue("$sort", (object?)expected.SortIndex ?? DBNull.Value);
            command.Parameters.AddWithValue("$branch", (object?)expected.Branch ?? DBNull.Value);
            command.Parameters.AddWithValue("$worktree", (object?)expected.WorktreePath ?? DBNull.Value);
            command.Parameters.AddWithValue("$settledAt", (object?)expected.PersistableSettledAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
            return command.ExecuteNonQuery() == 1;
        }
    }
}
