using System.Globalization;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>
    /// Updates ordering without replacing potentially newer sidebar preferences.
    /// The source of an explicit drag into the pin group may also become pinned.
    /// </summary>
    public void WriteThreadOrder(IEnumerable<KeyValuePair<string, ThreadUiState>> states, string? promotedThreadId = null)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            foreach (var (id, state) in states)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO thread_ui_state (thread_id, is_pinned, is_settled, is_archived, snoozed_until,
                        auto_settle, sort_index, branch, worktree_path, settled_at)
                    SELECT thread_id, $pinned, $settled, $archived, $snoozed, $auto, $sort, $branch, $worktree, $settledAt
                    FROM threads WHERE thread_id = $id
                    ON CONFLICT(thread_id) DO UPDATE SET sort_index = excluded.sort_index,
                        is_pinned = CASE WHEN $promote THEN 1 ELSE thread_ui_state.is_pinned END
                    WHERE thread_ui_state.sort_index IS NOT excluded.sort_index OR ($promote AND NOT thread_ui_state.is_pinned);
                    """;
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$pinned", state.IsPinned);
                command.Parameters.AddWithValue("$settled", state.IsSettled);
                command.Parameters.AddWithValue("$archived", state.IsArchived);
                command.Parameters.AddWithValue("$snoozed", (object?)state.SnoozedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
                command.Parameters.AddWithValue("$auto", state.AutoSettleEnabled);
                command.Parameters.AddWithValue("$sort", (object?)state.SortIndex ?? DBNull.Value);
                command.Parameters.AddWithValue("$branch", (object?)state.Branch ?? DBNull.Value);
                command.Parameters.AddWithValue("$worktree", (object?)state.WorktreePath ?? DBNull.Value);
                command.Parameters.AddWithValue("$settledAt", (object?)state.PersistableSettledAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
                command.Parameters.AddWithValue("$promote", id == promotedThreadId);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }
}
