using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public ThreadUiState? TryDropFirstSidebarPin(ThreadRecord thread, ThreadUiState? expected, string location)
    {
        if (thread is not { IsPinned: false, IsSettled: false, LocalSideChatParentId: null,
                ImportedConversation: null, ForkedFrom: null, IsBorrowedWorktree: false } ||
            thread.ProjectId is "default-workspace" or "libercode-local-scratch" ||
            !Path.IsPathFullyQualified(location) ||
            expected is { IsPinned: true } or { IsSettled: true } or { IsArchived: true } or
                { SnoozedUntil: not null } or { WorktreePath: not null } or { SettledAt: not null }) return null;

        lock (_sync)
        {
            using var db = OpenConnection();
            db.DefaultTimeout = 1;
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            // Shared read predicate: exact passive row, including the distinction
            // between absent UI state and a persisted row with default values.
            if (!OwnsSnoozeTarget(cmd, new(thread.ThreadId, thread.ProjectId, thread.Status, thread.LastActivityAt, expected),
                    null, out _)) return null;

            cmd.Parameters.Clear();
            cmd.CommandText = """
                SELECT (SELECT value FROM app_settings WHERE key=$locationKey),
                       (SELECT value FROM app_settings WHERE key=$groups),
                       EXISTS(SELECT 1 FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
                              WHERE COALESCE(u.is_pinned,t.is_pinned)<>0),
                       json_extract(source.payload_json,'$.forkedFrom') IS NULL AND
                           COALESCE(json_extract(source.payload_json,'$.isBorrowedWorktree'),0)=0
                FROM threads source WHERE source.thread_id=$id AND source.project_id=$project;
                """;
            cmd.Parameters.AddWithValue("$id", thread.ThreadId);
            cmd.Parameters.AddWithValue("$project", thread.ProjectId);
            cmd.Parameters.AddWithValue("$locationKey", "project.location:" + thread.ProjectId);
            cmd.Parameters.AddWithValue("$groups", SidebarActiveGroupDocument.Key);
            using (var reader = cmd.ExecuteReader())
            {
                if (!reader.Read() || reader.IsDBNull(0) || reader.GetString(0) != location ||
                    reader.GetBoolean(2) || !reader.GetBoolean(3) ||
                    !SidebarActiveGroupDocument.TryRead(reader.IsDBNull(1) ? null : reader.GetString(1), out var groups) ||
                    groups.Enabled && groups.Projects.Any(project => project.ProjectId == thread.ProjectId &&
                        project.Members.Any(member => member.ThreadId == thread.ThreadId))) return null;
            }
            var next = (expected ?? new ThreadUiState(false, false, false, null, true, null, null, null))
                with { IsPinned = true, SortIndex = 0 };
            WriteThreadUiState(db, tx, thread.ThreadId, next);
            tx.Commit();
            return next;
        }
    }
}
