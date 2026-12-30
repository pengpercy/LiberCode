using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // Pure membership preparation inside the existing fork transaction.
    // A refusal leaves the ordinary fork behavior intact, never a half-group.
    private static string? TryPrepareSidebarResponseForkGroup(SqliteConnection conn, SqliteTransaction tx,
        ThreadRecord source, ThreadRecord observed, ThreadRecord fork, string turnId, string location, string raw)
    {
        if (source.ThreadId != observed.ThreadId || source.ProjectId != observed.ProjectId ||
            source.Title != observed.Title || source is not { Status: ThreadStatus.Completed, IsPinned: false,
                IsSettled: false, ImportedConversation: null, LocalSideChatParentId: null,
                IsBorrowedWorktree: false, ForkedFrom: null, InteractionMode: InteractionMode.Default } ||
            observed is not { Status: ThreadStatus.Completed, IsPinned: false, IsSettled: false,
                ImportedConversation: null, LocalSideChatParentId: null, IsBorrowedWorktree: false,
                ForkedFrom: null, InteractionMode: InteractionMode.Default } ||
            source.Turns.Where(turn => turn.TurnId == turnId).Take(2).ToArray() is not [var currentTurn] ||
            observed.Turns.Where(turn => turn.TurnId == turnId).Take(2).ToArray() is not [var shownTurn] ||
            currentTurn.IsInherited || currentTurn.Execution is { Status: not ThreadStatus.Completed } ||
            currentTurn.Execution is { IsAgentWake: true } or { DeliveryRunId: not null } or { ScheduledPrompt: not null } ||
            JsonSerializer.Serialize(currentTurn, LiberCodeJsonContext.Default.ChatTurnRecord) !=
                JsonSerializer.Serialize(shownTurn, LiberCodeJsonContext.Default.ChatTurnRecord) ||
            string.IsNullOrEmpty(location) ||
            !IsSidebarGroupDraftProject(conn, tx, source.ProjectId, location) ||
            ReadSidebarGroupDraftSetting(conn, tx, SidebarActiveGroupDocument.Key) != raw ||
            !SidebarActiveGroupDocument.TryRead(raw, out var groups) || !groups.Enabled)
            return null;

        using (var owner = conn.CreateCommand())
        {
            owner.Transaction = tx;
            owner.CommandText = """
                SELECT 1 FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
                WHERE t.thread_id = $thread AND t.project_id = $project
                  AND COALESCE(u.is_archived,0) = 0 AND COALESCE(u.is_pinned,t.is_pinned) = 0
                  AND COALESCE(u.is_settled,t.is_settled) = 0 AND u.snoozed_until IS NULL
                  AND COALESCE(u.worktree_path,'') = ''
                  AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
                  AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.parent_id = t.thread_id AND
                    CASE WHEN NOT json_valid(d.payload_json) THEN 1
                      ELSE COALESCE(json_extract(d.payload_json,'$.State'),-1)
                        NOT IN ($done,$failed,$cancelled,$interrupted) END)
                  AND NOT EXISTS (SELECT 1 FROM composer_queue q WHERE q.thread_id = t.thread_id)
                  AND CASE WHEN p.value IS NULL THEN 1 WHEN NOT json_valid(p.value) THEN 0
                    WHEN json_type(p.value) != 'object' THEN 0 ELSE COALESCE(json_extract(p.value,'$.archived'),0) = 0
                    AND COALESCE(json_extract(p.value,'$.remoteHost'),'') = '' END;
                """;
            owner.Parameters.AddWithValue("$thread", source.ThreadId);
            owner.Parameters.AddWithValue("$project", source.ProjectId);
            owner.Parameters.AddWithValue("$done", (int)DelegatedTaskState.Completed);
            owner.Parameters.AddWithValue("$failed", (int)DelegatedTaskState.Failed);
            owner.Parameters.AddWithValue("$cancelled", (int)DelegatedTaskState.Cancelled);
            owner.Parameters.AddWithValue("$interrupted", (int)DelegatedTaskState.Interrupted);
            if (owner.ExecuteScalar() is null) return null;
        }

        if (groups.Projects.Any(project => project.ProjectId != source.ProjectId &&
            project.Members.Any(member => member.ThreadId == source.ThreadId))) return null;
        var ownProject = groups.Projects.SingleOrDefault(project => project.ProjectId == source.ProjectId);
        var existing = ownProject?.Members.SingleOrDefault(member => member.ThreadId == source.ThreadId);
        if (existing is not null)
            return SidebarActiveGroupDocument.Move(raw, groups.Revision, source.ProjectId, fork.ThreadId,
                expectedGroupId: null, targetName: null, targetGroupId: existing.GroupId);

        // Move normalizes the title by the existing bounded rules. A name
        // collision would join an arbitrary peer group: reject rather than
        // publish that staged transform, and never write it independently.
        var first = SidebarActiveGroupDocument.Move(raw, groups.Revision, source.ProjectId, source.ThreadId,
            expectedGroupId: null, targetName: source.Title, targetGroupId: null);
        if (first is null || !SidebarActiveGroupDocument.TryRead(first, out var staged) ||
            staged.Projects.SingleOrDefault(project => project.ProjectId == source.ProjectId) is not { } own ||
            own.Members.SingleOrDefault(member => member.ThreadId == source.ThreadId) is not { } member ||
            ownProject?.Groups.Any(group => group.Id == member.GroupId) == true)
            return null;
        return SidebarActiveGroupDocument.Move(first, staged.Revision, source.ProjectId, fork.ThreadId,
            expectedGroupId: null, targetName: null, targetGroupId: member.GroupId);
    }
}
