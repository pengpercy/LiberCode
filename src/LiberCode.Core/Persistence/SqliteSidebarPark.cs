using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // One read-only snapshot of the two selected owners. Another window may
    // have undone the park, removed the destination, or started new work while
    // the local inspector was saving. Do not deserialize entire histories.
    public bool CanNavigateAfterSidebarPark(ThreadRecord source, ThreadUiState park, ThreadRecord target)
    {
        if (source.ThreadId == target.ThreadId || source.ProjectId != target.ProjectId ||
            !park.IsSettled && !(park.SnoozedUntil > DateTimeOffset.UtcNow)) return false;
        using var connection = OpenSchemaReader(DatabasePath);
        using var read = connection.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = """
            SELECT t.thread_id, t.title, json_extract(t.payload_json, '$.status'),
                   COALESCE(json_extract(t.payload_json, '$.lastActivityAt'), t.updated_at),
                   json_array_length(t.payload_json, '$.turns')
              FROM threads t
              LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
              LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
             WHERE t.thread_id IN ($source, $target) AND t.project_id = $project
               AND COALESCE(u.is_archived, 0) = 0
               AND CASE WHEN t.thread_id = $source THEN
                   u.is_settled = $settled AND u.snoozed_until IS $until AND u.settled_at IS $at
                   ELSE COALESCE(u.is_settled, t.is_settled) = 0 AND u.snoozed_until IS NULL END
               AND (p.value IS NULL OR (COALESCE(json_extract(p.value, '$.archived'), 0) = 0
                  AND COALESCE(json_extract(p.value, '$.remoteHost'), '') = ''))
               AND json_extract(t.payload_json, '$.threadId') = t.thread_id
               AND json_extract(t.payload_json, '$.projectId') = t.project_id
               AND json_extract(t.payload_json, '$.localSideChatParentId') IS NULL
               AND json_extract(t.payload_json, '$.importedConversation') IS NULL
               AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
               AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.parent_id = t.thread_id
                   AND COALESCE(json_extract(d.payload_json, '$.State'), -1)
                       NOT IN ($completed, $failed, $cancelled, $interrupted));
            """;
        read.Parameters.AddWithValue("$source", source.ThreadId);
        read.Parameters.AddWithValue("$target", target.ThreadId);
        read.Parameters.AddWithValue("$project", source.ProjectId);
        read.Parameters.AddWithValue("$settled", park.IsSettled);
        read.Parameters.AddWithValue("$until", (object?)park.SnoozedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        read.Parameters.AddWithValue("$at", (object?)park.PersistableSettledAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        read.Parameters.AddWithValue("$completed", (int)DelegatedTaskState.Completed);
        read.Parameters.AddWithValue("$failed", (int)DelegatedTaskState.Failed);
        read.Parameters.AddWithValue("$cancelled", (int)DelegatedTaskState.Cancelled);
        read.Parameters.AddWithValue("$interrupted", (int)DelegatedTaskState.Interrupted);
        using var rows = read.ExecuteReader();
        var count = 0;
        while (rows.Read())
        {
            var expected = rows.GetString(0) == source.ThreadId ? source : target;
            if (rows.GetString(1) != expected.Title || rows.GetValue(2) is not long status || status != (int)expected.Status ||
                rows.GetValue(3) is not string stamp || !DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var activity) || activity != expected.LastActivityAt ||
                rows.GetValue(4) is not long turns || turns != expected.Turns.Count) return false;
            count++;
        }
        return count == 2;
    }
}
