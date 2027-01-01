using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const int HistoricalFoldMaxCards = 16;
    private const int HistoricalFoldMaxReceipts = 64;
    private const int HistoricalFoldMaxThreadBytes = 4 * 1024 * 1024;
    private const int HistoricalFoldMaxTaskBytes = 64 * 1024;

    /// <summary>
    /// Single bounded local metadata observation for initial historical card
    /// presentation only. Missing or ambiguous identity retains the existing
    /// visible card presentation. Does not update, recover or execute a task.
    /// </summary>
    public bool IsOwnedLocalHistoricalAgentFold(ThreadRecord owner, ChatTurnRecord record,
        IReadOnlyList<DelegatedTaskRecord> cards)
    {
        if (!OrdinaryLocalHistoricalFoldThread(owner) || !Guid.TryParseExact(owner.ProjectId, "N", out _) ||
            record.IsInherited || !HistoricalFoldIdentity(record.TurnId) ||
            record.Execution is not { Started: true, Status: ThreadStatus.Completed, ApplicationRunId: { } run,
                IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null, SenderTitle: null,
                ComposerQueueId: null, ScheduledPrompt: null, DeliveredTaskIds: null or { Count: 0 },
                ContinuationScope: null, SharedContinuation: false, ContextTransferAttached: false } ||
            !HistoricalFoldIdentity(run) || owner.Turns is not { Count: > 0 and <= 2048 } ||
            owner.Turns.Count(turn => turn.TurnId == record.TurnId || turn.Execution?.ApplicationRunId == run) != 1 ||
            cards.Count is <= 0 or > HistoricalFoldMaxCards) return false;

        var exact = new Dictionary<string, DelegatedTaskRecord>(StringComparer.Ordinal);
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            if (!HistoricalFoldIdentity(card.TaskId) || card.ParentThreadId != owner.ThreadId ||
                card.ParentRunId != run || !HistoricalFoldIdentity(card.ChildThreadId) ||
                card.ChildThreadId == owner.ThreadId ||
                card is not { IsNative: false, State: DelegatedTaskState.Completed, Isolation: DelegationIsolation.Shared,
                    WorktreePath: null, PendingApprovalId: null, InterruptedByHostExit: false,
                    WakeParent: false, WakeDelivered: false, NativeScope: null,
                    StartedAt: { } started, CompletedAt: { } ended } || ended < started || started < card.CreatedAt ||
                !exact.TryAdd(card.TaskId, card) || !children.Add(card.ChildThreadId!)) return false;
        }

        try
        {
            lock (_sync)
            {
                using var connection = OpenConnection();
                connection.DefaultTimeout = 1;
                using var tx = connection.BeginTransaction(deferred: true);
                if (!TryReadAutoSettleSetting(connection, tx, "project.location:" + owner.ProjectId, 8192, out var location) ||
                    string.IsNullOrWhiteSpace(location) || location.Any(char.IsControl) ||
                    !Path.IsPathFullyQualified(location) || WorkspaceFolderPaste.IsNetwork(location) ||
                    location.Contains("://", StringComparison.Ordinal) ||
                    !TryReadAutoSettleSetting(connection, tx, "guest.local-project:" + owner.ProjectId, 8192, out var guest) || guest is not null ||
                    !TryReadAutoSettleSetting(connection, tx, "project.promoted-from:" + owner.ProjectId, 8192, out var promoted) || promoted is not null ||
                    !IsExplicitLocalHistoricalFoldProject(connection, tx, owner.ProjectId)) return false;

                if (!HasExactLocalHistoricalFoldThread(connection, tx, owner.ThreadId, owner.ProjectId) ||
                    !HasExactHistoricalFoldTurn(connection, tx, owner.ThreadId, owner.ProjectId, record, run) ||
                    !HasExactHistoricalFoldReceipts(connection, tx, owner.ThreadId, run, exact, location)) return false;
                foreach (var child in children)
                    if (!HasExactLocalHistoricalFoldThread(connection, tx, child, owner.ProjectId)) return false;
                return true;
            }
        }
        catch (SqliteException) { return false; }
        catch (JsonException) { return false; }
    }

    private static bool HistoricalFoldIdentity(string? id) =>
        id is { Length: > 0 and <= 512 } && !string.IsNullOrWhiteSpace(id) &&
        !id.Any(ch => char.IsControl(ch) || char.IsSurrogate(ch));

    private static bool OrdinaryLocalHistoricalFoldThread(ThreadRecord thread) =>
        HistoricalFoldIdentity(thread.ThreadId) && thread.DeviceLabel == Environment.MachineName &&
        thread is { Status: ThreadStatus.Completed, ImportedConversation: null,
            LocalSideChatParentId: null, IsBorrowedWorktree: false, ForkedFrom: null,
            InteractionMode: InteractionMode.Default };

    // Only scope fields and top-level types are consulted. Unknown or
    // malformed scope is not a default local project, and action/configuration
    // values never leave the SQLite metadata projection.
    private static bool IsExplicitLocalHistoricalFoldProject(SqliteConnection connection, SqliteTransaction tx, string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            WITH source AS MATERIALIZED (
                SELECT CASE WHEN typeof(value)='text' AND length(CAST(value AS BLOB))<=65536
                    AND json_valid(value) THEN value END AS doc
                FROM app_settings WHERE key=$key
            )
            SELECT 1 FROM source WHERE json_type(doc)='object'
                AND (json_type(doc,'$.remoteHost')='null' OR
                    (json_type(doc,'$.remoteHost')='text' AND json_extract(doc,'$.remoteHost')=''))
                AND json_type(doc,'$.archived')='false'
                AND NOT EXISTS (SELECT 1 FROM json_each(doc) GROUP BY key COLLATE NOCASE HAVING COUNT(*)>1)
                AND NOT EXISTS (
                    SELECT 1 FROM json_each(doc)
                    WHERE NOT CASE
                        WHEN key IN ('title','remoteHost','workspace','checkoutGrouping') THEN type IN ('null','text')
                        WHEN key IN ('pinned','archived','cleanupDeletedWorktrees','cleanupIntegratedWorktrees',
                            'cleanupUnchangedWorktrees','overridesActions') THEN type IN ('true','false')
                        WHEN key IN ('worktreeIdleDays','worktreeSettledDays') THEN type='integer'
                        WHEN key='defaultModel' THEN type IN ('null','object')
                        WHEN key IN ('disabledProviderInstances','worktreeExcludedRepositories','actions','folders') THEN type IN ('null','array')
                        WHEN key IN ('actionApprovals','layoutApprovals') THEN type='object'
                        ELSE 0 END
                );
            """;
        command.Parameters.AddWithValue("$key", ProjectConfiguration.SettingKey(projectId));
        return command.ExecuteScalar() is long result && result == 1;
    }

    // Do not hydrate any child transcript. SQL projects only exact identity,
    // status and existing local scope flags from a capped valid payload.
    private static bool HasExactLocalHistoricalFoldThread(SqliteConnection connection, SqliteTransaction tx,
        string threadId, string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            WITH source AS MATERIALIZED (
                SELECT CASE WHEN typeof(t.payload_json)='text' AND length(CAST(t.payload_json AS BLOB)) <= $max
                    AND json_valid(t.payload_json) THEN t.payload_json END AS doc,
                    u.thread_id AS ui_id, u.is_archived AS archived, u.worktree_path AS worktree
                FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
                WHERE t.thread_id=$id AND t.project_id=$project
            )
            SELECT 1 FROM source WHERE json_type(doc)='object'
                AND json_type(doc,'$.threadId')='text' AND json_extract(doc,'$.threadId')=$id
                AND json_type(doc,'$.projectId')='text' AND json_extract(doc,'$.projectId')=$project
                AND json_type(doc,'$.deviceLabel')='text' AND json_extract(doc,'$.deviceLabel')=$device
                AND json_type(doc,'$.status')='integer' AND json_extract(doc,'$.status')=$completed
                AND json_type(doc,'$.interactionMode')='integer' AND json_extract(doc,'$.interactionMode')=$ordinary
                AND COALESCE(json_type(doc,'$.importedConversation'),'null')='null'
                AND COALESCE(json_type(doc,'$.localSideChatParentId'),'null')='null'
                AND COALESCE(json_type(doc,'$.isBorrowedWorktree'),'false')='false'
                AND COALESCE(json_type(doc,'$.forkedFrom'),'null')='null'
                AND json_type(doc,'$.turns')='array'
                AND (ui_id IS NULL OR (typeof(archived)='integer' AND archived=0 AND worktree IS NULL))
                AND NOT EXISTS (SELECT 1 FROM json_each(doc) GROUP BY key COLLATE NOCASE HAVING COUNT(*)>1);
            """;
        command.Parameters.AddWithValue("$max", HistoricalFoldMaxThreadBytes);
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$device", Environment.MachineName);
        command.Parameters.AddWithValue("$completed", (int)ThreadStatus.Completed);
        command.Parameters.AddWithValue("$ordinary", (int)InteractionMode.Default);
        return command.ExecuteScalar() is long result && result == 1;
    }

    // Only the target run/turn is materialized, not all history. Any alias
    // of the run or turn makes this observation ambiguous.
    private static bool HasExactHistoricalFoldTurn(SqliteConnection connection, SqliteTransaction tx,
        string parentId, string projectId, ChatTurnRecord expected, string run)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            WITH source AS MATERIALIZED (
                SELECT CASE WHEN typeof(payload_json)='text' AND length(CAST(payload_json AS BLOB)) <= $max
                    AND json_valid(payload_json) THEN payload_json END AS doc
                FROM threads WHERE thread_id=$id AND project_id=$project
            ), items AS MATERIALIZED (
                SELECT CASE WHEN item.type='object' THEN item.value END AS item
                FROM source, json_each(source.doc,'$.turns') item
            ), classified AS MATERIALIZED (
                SELECT item, CASE WHEN item IS NOT NULL
                    AND json_type(item,'$.turnId')='text'
                    AND length(CAST(json_extract(item,'$.turnId') AS BLOB)) BETWEEN 1 AND 2048
                    AND COALESCE(json_type(item,'$.execution'),'null') IN ('null','object')
                    AND COALESCE(json_type(item,'$.execution.applicationRunId'),'null') IN ('null','text')
                    AND NOT EXISTS (
                        SELECT 1 FROM json_each(item)
                        WHERE key COLLATE NOCASE IN ('turnId','execution')
                        GROUP BY key COLLATE NOCASE
                        HAVING COUNT(*)>1 OR MAX(key NOT IN ('turnId','execution'))=1
                    )
                    AND NOT EXISTS (
                        SELECT 1 FROM json_each(item,'$.execution')
                        WHERE key COLLATE NOCASE='applicationRunId'
                        GROUP BY key COLLATE NOCASE
                        HAVING COUNT(*)>1 OR MAX(key<>'applicationRunId')=1
                    )
                    THEN 1 ELSE 0 END AS valid
                FROM items
            )
            SELECT CASE WHEN valid=1 THEN item END FROM classified WHERE valid=0 OR
                json_extract(item,'$.turnId')=$turn OR json_extract(item,'$.execution.applicationRunId')=$run LIMIT 2;
            """;
        command.Parameters.AddWithValue("$max", HistoricalFoldMaxThreadBytes);
        command.Parameters.AddWithValue("$id", parentId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$turn", expected.TurnId);
        command.Parameters.AddWithValue("$run", run);
        using var row = command.ExecuteReader();
        if (!row.Read() || row.IsDBNull(0)) return false;
        using var document = JsonDocument.Parse(row.GetString(0));
        var value = document.RootElement;
        if (!HasUniqueHistoricalFoldKeys(value) || !value.TryGetProperty("execution", out var execution) ||
            !HasUniqueHistoricalFoldKeys(execution)) return false;
        var canonical = JsonSerializer.SerializeToElement(expected, LiberCodeJsonContext.Default.ChatTurnRecord);
        return JsonElement.DeepEquals(value, canonical) && !row.Read();
    }

    private static bool HasUniqueHistoricalFoldKeys(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() ==
        value.EnumerateObject().Count();

    private static bool HasExactHistoricalFoldReceipts(SqliteConnection connection, SqliteTransaction tx,
        string parentId, string run, IReadOnlyDictionary<string, DelegatedTaskRecord> cards, string location)
    {
        // Classify only bounded metadata for the parent receipt set. Payload
        // JSON crosses into managed code only for the exact selected run.
        // Unknown critical metadata even on another row fails closed.
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            WITH source AS MATERIALIZED (
                SELECT CASE WHEN typeof(task_id)='text' AND length(CAST(task_id AS BLOB))<=2048 THEN task_id END AS id,
                    CASE WHEN typeof(child_id)='text' AND length(CAST(child_id AS BLOB))<=2048 THEN child_id END AS child,
                    CASE WHEN typeof(payload_json)='text' AND length(CAST(payload_json AS BLOB)) <= $max
                        AND json_valid(payload_json) THEN payload_json END AS doc,
                    CASE WHEN child_id IS NULL OR (typeof(child_id)='text' AND length(CAST(child_id AS BLOB))<=2048)
                        THEN 1 ELSE 0 END AS child_ok
                FROM delegated_tasks WHERE parent_id=$parent LIMIT 65
            ), status AS MATERIALIZED (
                SELECT id, child, doc, CASE WHEN id IS NOT NULL AND child_ok=1 AND json_type(doc)='object'
                    AND json_type(doc,'$.TaskId')='text' AND json_extract(doc,'$.TaskId')=id
                    AND json_type(doc,'$.ParentThreadId')='text' AND json_extract(doc,'$.ParentThreadId')=$parent
                    AND json_type(doc,'$.ChildThreadId') IN ('null','text') AND json_extract(doc,'$.ChildThreadId') IS child
                    AND json_type(doc,'$.ParentRunId')='text'
                    AND length(CAST(json_extract(doc,'$.ParentRunId') AS BLOB)) BETWEEN 1 AND 2048
                    AND json_type(doc,'$.State')='integer' AND json_extract(doc,'$.State') BETWEEN 0 AND 6
                    AND json_type(doc,'$.IsNative') IN ('true','false') AND json_type(doc,'$.Selection')='object'
                    AND NOT EXISTS (SELECT 1 FROM json_each(doc) GROUP BY key COLLATE NOCASE HAVING COUNT(*)>1)
                    THEN 1 ELSE 0 END AS valid,
                    json_extract(doc,'$.ParentRunId') AS owner_run
                FROM source
            )
            SELECT id, child, valid, CASE WHEN valid=1 AND owner_run=$run THEN doc END,
                CASE WHEN owner_run=$run THEN 1 ELSE 0 END
            FROM status;
            """;
        command.Parameters.AddWithValue("$max", HistoricalFoldMaxTaskBytes);
        command.Parameters.AddWithValue("$parent", parentId);
        command.Parameters.AddWithValue("$run", run);
        using var rows = command.ExecuteReader();
        var count = 0;
        var found = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read())
        {
            if (++count > HistoricalFoldMaxReceipts || rows.IsDBNull(0) || rows.GetInt64(2) != 1)
                return false;
            if (rows.GetInt64(4) != 1) continue;
            if (rows.IsDBNull(1) || rows.IsDBNull(3)) return false;
            var id = rows.GetString(0);
            var child = rows.GetString(1);
            var raw = rows.GetString(3);
            var actual = DecodeDelegatedTask(raw, id, parentId);
            if (actual is null || child != actual.ChildThreadId || actual.ParentRunId != run ||
                !cards.TryGetValue(id, out var expected) || actual != expected || !found.Add(id) ||
                actual.WorkingDirectory is { } directory && !string.Equals(directory, location, StringComparison.Ordinal))
                return false;
            using var document = JsonDocument.Parse(raw);
            if (!HasUniqueHistoricalFoldKeys(document.RootElement) ||
                !JsonElement.DeepEquals(document.RootElement,
                    JsonSerializer.SerializeToElement(actual, DelegationJsonContext.Default.DelegatedTaskRecord))) return false;
        }
        return found.Count == cards.Count;
    }
}
