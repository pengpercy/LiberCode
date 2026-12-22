using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record SidebarGroupDraft(string Body, Guid Revision);

public sealed partial class SqliteOrchestrationEngine
{
    public const int SidebarGroupDraftMaximumLength = 32_000;

    private const int SidebarGroupDraftMaximumRowsPerProject = 128;

    public bool HasSavedSidebarGroupDraft(string projectId, string location) =>
        ReadSavedSidebarGroupDrafts(projectId, location, previewOnly: true).Count > 0;

    public IReadOnlyList<SidebarGroupDraft> ReadSavedSidebarGroupDrafts(string projectId, string location) =>
        ReadSavedSidebarGroupDrafts(projectId, location, previewOnly: false);

    private IReadOnlyList<SidebarGroupDraft> ReadSavedSidebarGroupDrafts(string projectId, string location, bool previewOnly)
    {
        if (!IsSidebarGroupDraftAddress(projectId, location)) return [];
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: true);
        if (!IsSidebarGroupDraftProject(conn, tx, projectId, location)) return [];
        var result = new List<SidebarGroupDraft>();
        var currentRootToken = SidebarGroupDraftRootToken(location);
        var prefix = SidebarGroupDraftPrefix(projectId);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT key, CASE WHEN $preview THEN substr(value, 1, 33) ELSE value END
            FROM app_settings
            WHERE key >= $prefix AND key < $end AND length(value) BETWEEN 33 AND $maximum
            ORDER BY key LIMIT $rows;
            """;
        cmd.Parameters.AddWithValue("$preview", previewOnly);
        cmd.Parameters.AddWithValue("$prefix", prefix);
        cmd.Parameters.AddWithValue("$end", prefix[..^1] + ";");
        cmd.Parameters.AddWithValue("$maximum", SidebarGroupDraftMaximumLength + 32);
        cmd.Parameters.AddWithValue("$rows", SidebarGroupDraftMaximumRowsPerProject);
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            var key = rows.GetString(0);
            if (key.Length != prefix.Length + 32 + 1 + currentRootToken.Length ||
                key[prefix.Length + 32] != ':' || !Guid.TryParseExact(key.AsSpan(prefix.Length, 32), "N", out _) ||
                !key.AsSpan(prefix.Length + 33).SequenceEqual(currentRootToken) ||
                !TryReadSidebarGroupDraftValue(rows.GetString(1), out var draft) || draft is null || draft.Body.Length == 0)
                continue;
            result.Add(draft);
            if (previewOnly) break;
        }
        return result;
    }

    public SidebarGroupDraft? ReadSidebarGroupDraft(string projectId, Guid groupId, string location)
    {
        if (SidebarGroupDraftKey(projectId, groupId, location) is not { } key) return null;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: true);
        if (!IsSidebarGroupDraftProject(conn, tx, projectId, location)) return null;
        var raw = ReadSidebarGroupDraftSetting(conn, tx, key);
        return TryReadSidebarGroupDraftValue(raw, out var result) ? result : null;
    }

    public bool TryReadActiveSidebarGroupDraft(string projectId, Guid groupId, string location, out SidebarGroupDraft? draft)
    {
        draft = null;
        if (SidebarGroupDraftKey(projectId, groupId, location) is not { } key) return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: true);
        return IsSidebarGroupDraftProject(conn, tx, projectId, location) &&
            ReadSidebarGroupDraftGroup(conn, tx, projectId, groupId, out _) is not null &&
            TryReadSidebarGroupDraftValue(ReadSidebarGroupDraftSetting(conn, tx, key), out draft);
    }

    public bool TryWriteSidebarGroupDraft(string projectId, Guid groupId, string location,
        string body, Guid? expectedRevision, out SidebarGroupDraft? saved)
    {
        saved = null;
        if (body.Length > SidebarGroupDraftMaximumLength || body.Contains('\0') ||
            SidebarGroupDraftKey(projectId, groupId, location) is not { } key) return false;
        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            if (!IsSidebarGroupDraftProject(conn, tx, projectId, location) ||
                ReadSidebarGroupDraftGroup(conn, tx, projectId, groupId, out _) is null ||
                !TryReadSidebarGroupDraftValue(ReadSidebarGroupDraftSetting(conn, tx, key), out var current) ||
                current?.Revision != expectedRevision)
                return false;
            if (string.Equals(current?.Body ?? "", body, StringComparison.Ordinal))
            {
                saved = current;
                return true;
            }
            if (current is null && CountSidebarGroupDrafts(conn, tx, projectId) >= SidebarGroupDraftMaximumRowsPerProject)
                return false;
            // Keep a versioned empty record after a clear to reject a stale writer
            // that saw no record before an intervening write/clear.
            saved = new(body, Guid.NewGuid());
            WriteSidebarGroupDraftSetting(conn, tx, key, saved.Revision.ToString("N") + body);
            tx.Commit();
            return true;
        }
    }

    public ThreadRecord? TryCreateThreadAndQueueSidebarGroupDraft(StoredComposerPrompt prompt, string projectId,
        Guid groupId, string projectLocation, string projectName, string title, string body, Guid revision,
        RuntimeMode runtimeMode, InteractionMode interactionMode)
    {
        if (SidebarGroupDraftKey(projectId, groupId, projectLocation) is not { } key ||
            revision == Guid.Empty || prompt.Id == Guid.Empty || !string.IsNullOrEmpty(prompt.ThreadId) ||
            runtimeMode != RuntimeMode.ApprovalRequired || prompt.RuntimeCeiling != RuntimeMode.ApprovalRequired ||
            interactionMode != InteractionMode.Default || prompt.InteractionCeiling != InteractionMode.Default ||
            prompt.Selection.Driver != ProviderDriverKind.Codex || prompt.RequiredLocalCheckout != projectLocation ||
            body.Length > SidebarGroupDraftMaximumLength || string.IsNullOrWhiteSpace(body) ||
            !string.Equals(prompt.Text, body, StringComparison.Ordinal) ||
            prompt.Claimed || prompt.ReplyTurnId is not null || prompt.Attachments is { Length: > 0 } ||
            prompt.FreshContext || prompt.ReviewCommandOnRestart || StoredComposerPrompt.RequiresCommandReview(prompt.Text.TrimStart()))
            return null;

        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            if (!IsSidebarGroupDraftProject(conn, tx, projectId, projectLocation, prompt.Selection.InstanceId) ||
                ReadSidebarGroupDraftGroup(conn, tx, projectId, groupId, out var rawGroups) is not { } groups ||
                !TryReadSidebarGroupDraftValue(ReadSidebarGroupDraftSetting(conn, tx, key), out var saved) ||
                saved?.Revision != revision || !string.Equals(saved.Body, body, StringComparison.Ordinal))
                return null;
            var record = NewThreadRecord(projectId, projectName, title, prompt.Selection, runtimeMode, interactionMode);
            if (SidebarActiveGroupDocument.Move(rawGroups, groups.Revision, projectId, record.ThreadId,
                expectedGroupId: null, targetName: null, targetGroupId: groupId) is not { } nextGroups)
                return null;
            var json = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, record, json);
            AppendEventInternal(conn, tx, record.ThreadId, "thread.created", json);
            RebuildFtsInternal(conn, tx, record);
            if (!InsertComposerPrompt(conn, tx, prompt with { ThreadId = record.ThreadId, SuppressStagedComposerModel = true }, promote: false)) return null;
            WriteSidebarGroupDraftSetting(conn, tx, SidebarActiveGroupDocument.Key, nextGroups);
            WriteSidebarGroupDraftSetting(conn, tx, key, Guid.NewGuid().ToString("N"));
            tx.Commit();
            return record;
        }
    }

    private static bool IsSidebarGroupDraftProject(SqliteConnection conn, SqliteTransaction tx, string projectId, string location,
        string? providerInstanceId = null)
    {
        if (!string.Equals(ReadSidebarGroupDraftSetting(conn, tx, "project.location:" + projectId), location,
            StringComparison.Ordinal)) return false;
        var project = ProjectConfiguration.Read(ReadSidebarGroupDraftSetting(conn, tx, ProjectConfiguration.SettingKey(projectId)));
        return !project.Archived && string.IsNullOrEmpty(project.RemoteHost) &&
            (providerInstanceId is null || !project.IsProviderDisabled(providerInstanceId));
    }

    private static SidebarActiveGroupState? ReadSidebarGroupDraftGroup(SqliteConnection conn, SqliteTransaction tx,
        string projectId, Guid groupId, out string? raw)
    {
        raw = ReadSidebarGroupDraftSetting(conn, tx, SidebarActiveGroupDocument.Key);
        if (!SidebarActiveGroupDocument.TryRead(raw, out var state) || !state.Enabled ||
            state.Projects.FirstOrDefault(project => project.ProjectId == projectId) is not { } project ||
            !project.Groups.Any(group => group.Id == groupId)) return null;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT 1 FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project AND COALESCE(u.is_archived, 0) = 0;
            """;
        var member = cmd.Parameters.Add("$thread", SqliteType.Text);
        cmd.Parameters.AddWithValue("$project", projectId);
        foreach (var row in project.Members)
        {
            if (row.GroupId != groupId) continue;
            member.Value = row.ThreadId;
            if (cmd.ExecuteScalar() is not null) return state;
        }
        return null;
    }

    private static string? SidebarGroupDraftKey(string projectId, Guid groupId, string location) =>
        groupId != Guid.Empty && IsSidebarGroupDraftAddress(projectId, location)
            ? SidebarGroupDraftPrefix(projectId) + groupId.ToString("N") + ":" + SidebarGroupDraftRootToken(location) : null;

    private static bool IsSidebarGroupDraftAddress(string projectId, string location) =>
        projectId.Length is > 0 and <= 256 && location.Length is > 0 and <= 4096 &&
        !projectId.Any(char.IsControl) && !location.Contains('\0');

    // Encode the project identifier as one unambiguous segment, including
    // embedded punctuation, so a prefix cannot match another project's rows.
    internal static string SidebarGroupDraftPrefix(string projectId) =>
        "sidebar.group-text-draft.v1:" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(projectId)) + ":";

    private static string SidebarGroupDraftRootToken(string location) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(location)));

    private static long CountSidebarGroupDrafts(SqliteConnection conn, SqliteTransaction tx, string projectId)
    {
        var prefix = SidebarGroupDraftPrefix(projectId);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM app_settings WHERE key >= $prefix AND key < $end;";
        cmd.Parameters.AddWithValue("$prefix", prefix);
        cmd.Parameters.AddWithValue("$end", prefix[..^1] + ";");
        return (long)cmd.ExecuteScalar()!;
    }

    private static bool TryReadSidebarGroupDraftValue(string? raw, out SidebarGroupDraft? draft)
    {
        draft = null;
        if (raw is null) return true;
        if (raw.Length is < 32 or > SidebarGroupDraftMaximumLength + 32 ||
            !Guid.TryParseExact(raw.AsSpan(0, 32), "N", out var revision) || revision == Guid.Empty)
            return false;
        draft = new(raw[32..], revision);
        return true;
    }

    private static string? ReadSidebarGroupDraftSetting(SqliteConnection conn, SqliteTransaction tx, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    private static void WriteSidebarGroupDraftSetting(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO app_settings(key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

}
