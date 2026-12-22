using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record LocalIssueLinkedThread(string ThreadId, string ProjectId, string Title, DateTimeOffset? ArchivedAt,
    bool Settled, bool Archived);

public sealed partial class SqliteOrchestrationEngine
{
    private const string LocalIssueLinkSchema = """
        CREATE TABLE IF NOT EXISTS local_issue_thread_links (
            tracker TEXT NOT NULL,
            host_key TEXT NOT NULL,
            scope_key TEXT NOT NULL,
            issue_key TEXT NOT NULL,
            thread_id TEXT NOT NULL,
            PRIMARY KEY (tracker, host_key, scope_key, issue_key, thread_id)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS idx_local_issue_links_thread ON local_issue_thread_links(thread_id);
        CREATE TRIGGER IF NOT EXISTS cleanup_deleted_thread_issue_links
        AFTER DELETE ON threads
        BEGIN
            DELETE FROM local_issue_thread_links WHERE thread_id = OLD.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS stamp_thread_archive_insert
        AFTER INSERT ON thread_ui_state
        WHEN NEW.is_archived = 1 AND NEW.archived_at IS NULL
        BEGIN
            UPDATE thread_ui_state SET archived_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE thread_id = NEW.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS stamp_thread_archive_change
        AFTER UPDATE OF is_archived ON thread_ui_state
        WHEN NEW.is_archived <> OLD.is_archived
        BEGIN
            UPDATE thread_ui_state
            SET archived_at = CASE WHEN NEW.is_archived = 1 THEN strftime('%Y-%m-%dT%H:%M:%fZ', 'now') END
            WHERE thread_id = NEW.thread_id;
        END;
        """;

    private readonly record struct LocalIssueKey(string Tracker, string Host, string Scope, string Key)
    {
        public static LocalIssueKey? Create(string tracker, string host, string scope, string key)
        {
            static bool Token(string text, int max) => text.Length > 0 && text.Length <= max && !text.Any(char.IsControl);
            tracker = tracker.Trim();
            host = host.Trim();
            scope = scope.Trim();
            key = key.Trim();
            return Token(tracker, 40) && Token(host, 255) && Token(scope, 256) && Token(key, 128) &&
                Uri.CheckHostName(host) != UriHostNameType.Unknown
                ? new(tracker, host.ToLowerInvariant(), scope.ToLowerInvariant(), key) : null;
        }

        public void Bind(SqliteCommand cmd)
        {
            cmd.Parameters.AddWithValue("$tracker", Tracker);
            cmd.Parameters.AddWithValue("$host", Host);
            cmd.Parameters.AddWithValue("$scope", Scope);
            cmd.Parameters.AddWithValue("$key", Key);
        }
    }

    /// <summary>Links a durable local thread to a user-entered issue identity; never calls its tracker.</summary>
    public bool SetLocalIssueThreadLink(string threadId, string tracker, string host, string scope, string key, bool linked)
    {
        if (LocalIssueKey.Create(tracker, host, scope, key) is not { } issue) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = linked ? """
            INSERT INTO local_issue_thread_links (tracker, host_key, scope_key, issue_key, thread_id)
            SELECT $tracker, $host, $scope, $key, t.thread_id
            FROM threads t LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE t.thread_id = $thread
              AND CASE WHEN json_valid(t.payload_json)
                THEN json_extract(t.payload_json, '$.localSideChatParentId') IS NULL ELSE 0 END
              AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
                THEN COALESCE(json_extract(p.value, '$.remoteHost'), '') = '' ELSE 0 END
            ON CONFLICT(tracker, host_key, scope_key, issue_key, thread_id) DO NOTHING;
            """ : """
            DELETE FROM local_issue_thread_links WHERE tracker = $tracker AND host_key = $host
                AND scope_key = $scope AND issue_key = $key AND thread_id = $thread;
            """;
        issue.Bind(command);
        command.Parameters.AddWithValue("$thread", threadId);
        return command.ExecuteNonQuery() == 1;
    }

    public static bool IsValidLocalIssueIdentity(string tracker, string host, string scope, string key) =>
        LocalIssueKey.Create(tracker, host, scope, key) is not null;

    /// <summary>Explicit picker link; verifies the same local unarchived project and thread in the insert.</summary>
    public bool TryLinkUnarchivedLocalIssueThread(string projectId, string projectRoot, string threadId,
        string expectedTitle, string expectedHiddenTags, string tracker, string host, string scope, string key)
    {
        if (LocalIssueKey.Create(tracker, host, scope, key) is not { } issue) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            INSERT INTO local_issue_thread_links (tracker, host_key, scope_key, issue_key, thread_id)
            SELECT $tracker, $host, $scope, $key, t.thread_id
            FROM threads t
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
              AND location.value = $root
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project
              AND t.title = $title COLLATE BINARY
              AND COALESCE(u.is_archived, 0) = 0
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
              AND COALESCE((SELECT value FROM app_settings WHERE key = 'workspace.sidebar.hidden-thread-tags'), '') = $hidden COLLATE BINARY
              AND NOT EXISTS (SELECT 1 FROM thread_tags tag WHERE tag.thread_id = t.thread_id
                  AND instr(char(10) || $hidden || char(10), char(10) || tag.tag || char(10)) > 0)
              AND CASE WHEN json_valid(t.payload_json) THEN
                  json_extract(t.payload_json, '$.threadId') = t.thread_id COLLATE BINARY AND
                  json_extract(t.payload_json, '$.projectId') = t.project_id COLLATE BINARY AND
                  json_extract(t.payload_json, '$.title') = $title COLLATE BINARY AND
                  json_extract(t.payload_json, '$.localSideChatParentId') IS NULL AND
                  json_extract(t.payload_json, '$.importedConversation') IS NULL ELSE 0 END
              AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value) THEN
                  COALESCE(json_extract(p.value, '$.remoteHost'), '') = '' AND
                  COALESCE(json_extract(p.value, '$.archived'), 0) = 0 ELSE 0 END
            ON CONFLICT(tracker, host_key, scope_key, issue_key, thread_id) DO NOTHING;
            """;
        issue.Bind(command);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$root", projectRoot);
        command.Parameters.AddWithValue("$title", expectedTitle);
        command.Parameters.AddWithValue("$hidden", expectedHiddenTags);
        command.Parameters.AddWithValue("$thread", threadId);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Reads only linked local conversation summaries, not online issue data or complete transcripts.</summary>
    public IReadOnlyList<LocalIssueLinkedThread> FindLocalIssueThreads(string tracker, string host, string scope, string key)
    {
        if (LocalIssueKey.Create(tracker, host, scope, key) is not { } issue) return [];
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT t.thread_id, t.project_id, t.title, u.archived_at, COALESCE(u.is_settled,t.is_settled),
                COALESCE(u.is_archived,0),
                CASE WHEN json_valid(t.payload_json) THEN json_extract(t.payload_json, '$.lastActivityAt') END,
                t.updated_at
            FROM local_issue_thread_links l
            JOIN threads t ON t.thread_id = l.thread_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            WHERE l.tracker = $tracker AND l.host_key = $host AND l.scope_key = $scope AND l.issue_key = $key
              AND CASE WHEN json_valid(t.payload_json)
                THEN json_extract(t.payload_json, '$.localSideChatParentId') IS NULL ELSE 0 END;
            """;
        issue.Bind(command);
        using var rows = command.ExecuteReader();
        var found = new List<(LocalIssueLinkedThread Thread, DateTimeOffset? Activity)>();
        DateTimeOffset? ReadTime(int column) => !rows.IsDBNull(column) &&
            DateTimeOffset.TryParse(rows.GetString(column), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime() : null;
        while (rows.Read())
        {
            var archived = rows.GetBoolean(5);
            var thread = new LocalIssueLinkedThread(rows.GetString(0), rows.GetString(1), rows.GetString(2),
                archived ? ReadTime(3) : null, rows.GetBoolean(4), archived);
            found.Add((thread, ReadTime(6) ?? ReadTime(7)));
        }
        return found.OrderByDescending(item => item.Activity).ThenBy(item => item.Thread.ThreadId, StringComparer.Ordinal)
            .Select(item => item.Thread).ToArray();
    }
}
