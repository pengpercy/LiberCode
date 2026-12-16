using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed record SidebarPinDropState(ThreadRecord Thread, ThreadUiState? State, int NextRank);

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryDropPinnedSidebarThread(IReadOnlyList<SidebarPinDropState> plan, string sourceId) =>
        TryMoveToActiveSidebar(plan, sourceId, restoreSettled: false);

    public bool TryDropSettledSidebarThread(IReadOnlyList<SidebarPinDropState> plan, string sourceId) =>
        TryMoveToActiveSidebar(plan, sourceId, restoreSettled: true);

    public Dictionary<string, string> ReadSidebarManualSettledOrders()
    {
        const string prefix = "sidebar.manualSettledOrder:";
        using var db = OpenConnection();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT substr(key, $offset), value FROM app_settings
            WHERE key >= $prefix AND key < $past
            AND length(value) <= 65536 ORDER BY key LIMIT 4096;
            """;
        cmd.Parameters.AddWithValue("$offset", prefix.Length + 1);
        cmd.Parameters.AddWithValue("$prefix", prefix);
        cmd.Parameters.AddWithValue("$past", "sidebar.manualSettledOrder;");
        using var rows = cmd.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (rows.Read())
        {
            var value = rows.GetString(1);
            if (value.Count(c => c == '\n') < 512) result.Add(rows.GetString(0), value);
        }
        return result;
    }

    public bool TryDropActiveIntoSettled(IReadOnlyList<SidebarPinDropState> plan, string sourceId,
        string? expectedOrder, IReadOnlyList<string> order, DateTimeOffset settledAt)
    {
        if (order.Count != plan.Count || order.Any(id => id.Contains('\n')) ||
            !order.ToHashSet(StringComparer.Ordinal).SetEquals(plan.Select(row => row.Thread.ThreadId))) return false;
        return TryMoveToActiveSidebar(plan, sourceId, restoreSettled: false,
            (expectedOrder, string.Join('\n', order), settledAt));
    }

    private bool TryMoveToActiveSidebar(IReadOnlyList<SidebarPinDropState> plan, string sourceId, bool restoreSettled,
        (string? Expected, string Next, DateTimeOffset Time)? intoSettled = null)
    {
        if (plan.Count < 2 || plan.Count > 512 || plan.Select(row => row.Thread.ThreadId).Distinct().Count() != plan.Count ||
            plan.SingleOrDefault(row => row.Thread.ThreadId == sourceId) is not { } source ||
            (intoSettled.HasValue ? source.Thread.IsPinned || source.Thread.IsSettled || source.State is { IsSettled: true } :
             restoreSettled ? source.Thread.IsPinned || !source.Thread.IsSettled || source.State is not { IsSettled: true }
                : !source.Thread.IsPinned || source.Thread.IsSettled)) return false;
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
                var wasSettled = intoSettled.HasValue ? thread.ThreadId != sourceId : restoreSettled && thread.ThreadId == sourceId;
                if (thread.ProjectId != source.Thread.ProjectId || thread.LocalSideChatParentId is not null ||
                    thread.ImportedConversation is not null || thread.IsSettled != wasSettled ||
                    (restoreSettled || intoSettled.HasValue) && thread.IsPinned ||
                    thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                        ThreadStatus.Failed or ThreadStatus.Cancelled) ||
                    state is { IsArchived: true } or { SnoozedUntil: not null } ||
                    (state?.IsSettled ?? false) != wasSettled) return false;
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    SELECT u.thread_id, u.sort_index,
                           COALESCE(json_extract(t.payload_json,'$.lastActivityAt'),t.updated_at), u.settled_at
                    FROM threads t
                    LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
                    LEFT JOIN app_settings p ON p.key='project.settings:' || t.project_id
                    WHERE t.thread_id=$id AND t.project_id=$project
                      AND json_extract(t.payload_json,'$.status')=$status
                      AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
                      AND json_extract(t.payload_json,'$.importedConversation') IS NULL
                      AND COALESCE(u.is_pinned,t.is_pinned)=$pinned
                      AND COALESCE(u.is_settled,t.is_settled)=$settled AND COALESCE(u.is_archived,0)=0
                      AND u.snoozed_until IS NULL
                      AND (p.value IS NULL OR (COALESCE(json_extract(p.value,'$.archived'),0)=0
                          AND COALESCE(json_extract(p.value,'$.remoteHost'),'')=''))
                      AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=$id);
                    """;
                cmd.Parameters.AddWithValue("$id", thread.ThreadId);
                cmd.Parameters.AddWithValue("$project", thread.ProjectId);
                cmd.Parameters.AddWithValue("$status", (int)thread.Status);
                cmd.Parameters.AddWithValue("$pinned", thread.IsPinned);
                cmd.Parameters.AddWithValue("$settled", wasSettled);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read() || reader.IsDBNull(0) != (state is null) ||
                    (reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1)) != state?.SortIndex ||
                    reader.IsDBNull(2) || !DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var activity) || activity != thread.LastActivityAt) return false;
                DateTimeOffset? settledAt = null;
                if (!reader.IsDBNull(3))
                {
                    if (!DateTimeOffset.TryParse(reader.GetString(3), CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var persisted)) return false;
                    settledAt = persisted;
                }
                if (settledAt != (wasSettled ? state?.SettledAt : null)) return false;
            }
            if (intoSettled is { } move)
            {
                cmd.Parameters.Clear();
                // Another window may have added a shelf row since preview, even
                // when every row in the submitted plan still matches individually.
                cmd.CommandText = """
                    SELECT t.thread_id FROM threads t
                    LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
                    WHERE t.project_id=$project AND COALESCE(u.is_settled,t.is_settled)=1
                      AND COALESCE(u.is_pinned,t.is_pinned)=0 AND COALESCE(u.is_archived,0)=0
                      AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
                      AND json_extract(t.payload_json,'$.importedConversation') IS NULL;
                    """;
                cmd.Parameters.AddWithValue("$project", source.Thread.ProjectId);
                var persistedIds = new HashSet<string>(StringComparer.Ordinal);
                using (var rows = cmd.ExecuteReader())
                    while (rows.Read()) persistedIds.Add(rows.GetString(0));
                if (!persistedIds.SetEquals(plan.Where(row => row.Thread.ThreadId != sourceId)
                    .Select(row => row.Thread.ThreadId))) return false;
                cmd.Parameters.Clear();
                cmd.CommandText = "SELECT value FROM app_settings WHERE key=$key;";
                cmd.Parameters.AddWithValue("$key", "sidebar.manualSettledOrder:" + source.Thread.ProjectId);
                if (cmd.ExecuteScalar() as string != move.Expected) return false;
                cmd.Parameters.AddWithValue("$next", move.Next);
                cmd.CommandText = """
                    INSERT INTO app_settings(key,value) VALUES($key,$next)
                    ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                    """;
                if (cmd.ExecuteNonQuery() != 1) return false;
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    INSERT INTO thread_ui_state(thread_id,is_settled,is_pinned,is_archived,auto_settle,settled_at)
                    VALUES($id,1,0,0,1,$time)
                    ON CONFLICT(thread_id) DO UPDATE SET is_settled=1, settled_at=excluded.settled_at;
                    """;
                cmd.Parameters.AddWithValue("$id", sourceId);
                cmd.Parameters.AddWithValue("$time", move.Time.ToString("O", CultureInfo.InvariantCulture));
                if (cmd.ExecuteNonQuery() != 1) return false;
                tx.Commit();
                return true;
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
                        is_pinned=CASE WHEN $source THEN 0 ELSE thread_ui_state.is_pinned END,
                        is_settled=CASE WHEN $restore THEN 0 ELSE thread_ui_state.is_settled END,
                        settled_at=CASE WHEN $restore THEN NULL ELSE thread_ui_state.settled_at END;
                    """;
                cmd.Parameters.AddWithValue("$id", row.Thread.ThreadId);
                cmd.Parameters.AddWithValue("$rank", row.NextRank);
                cmd.Parameters.AddWithValue("$pinned", row.Thread.IsPinned && !unpin);
                cmd.Parameters.AddWithValue("$source", unpin);
                cmd.Parameters.AddWithValue("$restore", restoreSettled && unpin);
                if (cmd.ExecuteNonQuery() != 1) return false;
            }
            tx.Commit();
            return true;
        }
    }
}
