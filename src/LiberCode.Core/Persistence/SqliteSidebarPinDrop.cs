using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed record SidebarPinDropState(ThreadRecord Thread, ThreadUiState? State, int NextRank);

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryDropPinnedSidebarThread(IReadOnlyList<SidebarPinDropState> plan, string sourceId)
    {
        if (plan.Count < 2 || plan.Count > 512 || plan.Select(row => row.Thread.ThreadId).Distinct().Count() != plan.Count ||
            plan.SingleOrDefault(row => row.Thread.ThreadId == sourceId) is not { Thread.IsPinned: true } source) return false;
        lock (_sync)
        {
            using var db = OpenConnection();
            db.DefaultTimeout = 1;
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            foreach (var row in plan)
            {
                var thread = row.Thread;
                var state = row.State;
                if (thread.ProjectId != source.Thread.ProjectId || thread.LocalSideChatParentId is not null ||
                    thread.ImportedConversation is not null || thread.IsSettled ||
                    thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                        ThreadStatus.Failed or ThreadStatus.Cancelled) ||
                    state is { IsArchived: true } or { IsSettled: true } or { SnoozedUntil: not null }) return false;
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    SELECT u.thread_id, u.sort_index,
                           COALESCE(json_extract(t.payload_json,'$.lastActivityAt'),t.updated_at)
                    FROM threads t
                    LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
                    LEFT JOIN app_settings p ON p.key='project.settings:' || t.project_id
                    WHERE t.thread_id=$id AND t.project_id=$project
                      AND json_extract(t.payload_json,'$.status')=$status
                      AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
                      AND json_extract(t.payload_json,'$.importedConversation') IS NULL
                      AND COALESCE(u.is_pinned,t.is_pinned)=$pinned
                      AND COALESCE(u.is_settled,t.is_settled)=0 AND COALESCE(u.is_archived,0)=0
                      AND u.snoozed_until IS NULL AND u.settled_at IS NULL
                      AND (p.value IS NULL OR (COALESCE(json_extract(p.value,'$.archived'),0)=0
                          AND COALESCE(json_extract(p.value,'$.remoteHost'),'')=''))
                      AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=$id);
                    """;
                cmd.Parameters.AddWithValue("$id", thread.ThreadId);
                cmd.Parameters.AddWithValue("$project", thread.ProjectId);
                cmd.Parameters.AddWithValue("$status", (int)thread.Status);
                cmd.Parameters.AddWithValue("$pinned", thread.IsPinned);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read() || reader.IsDBNull(0) != (state is null) ||
                    (reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1)) != state?.SortIndex ||
                    reader.IsDBNull(2) || !DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var activity) || activity != thread.LastActivityAt) return false;
            }
            foreach (var row in plan)
            {
                var unpin = row.Thread.ThreadId == sourceId;
                if (!unpin && row.NextRank == row.State?.SortIndex) continue;
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    INSERT INTO thread_ui_state(thread_id,is_pinned,is_settled,is_archived,auto_settle,sort_index)
                    VALUES($id,$pinned,0,0,1,$rank)
                    ON CONFLICT(thread_id) DO UPDATE SET sort_index=excluded.sort_index,
                        is_pinned=CASE WHEN $unpin THEN 0 ELSE thread_ui_state.is_pinned END;
                    """;
                cmd.Parameters.AddWithValue("$id", row.Thread.ThreadId);
                cmd.Parameters.AddWithValue("$rank", row.NextRank);
                cmd.Parameters.AddWithValue("$pinned", row.Thread.IsPinned && !unpin);
                cmd.Parameters.AddWithValue("$unpin", unpin);
                if (cmd.ExecuteNonQuery() != 1) return false;
            }
            tx.Commit();
            return true;
        }
    }
}
