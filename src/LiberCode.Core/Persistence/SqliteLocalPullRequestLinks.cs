using System.Globalization;
using System.Text;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed record LocalPullRequestPaletteLink(string ThreadId, string ProjectId,
    string Repository, int Number);

public sealed record LocalPullRequestLinkedThreadSummary(string ThreadId, string Title,
    bool Settled, bool Archived, DateTimeOffset? ArchivedAt);

public sealed record LocalPullRequestLinkedThreadSummaries(
    IReadOnlyList<LocalPullRequestLinkedThreadSummary> Threads, bool HasMore);

public sealed partial class SqliteOrchestrationEngine
{
    // Use the existing link table and its thread-deletion trigger. This discriminator
    // cannot be entered through the generic Issue form (LocalIssueKey rejects controls).
    private const string PullRequestTracker = "github\u001fpull-request";
    private const string PullRequestDismissal = "github\u001fpull-request-dismissed";
    private const string LocalPullRequestOwner = """
        COALESCE(u.is_archived, 0) = 0
        AND CASE WHEN json_valid(t.payload_json)
            THEN json_extract(t.payload_json, '$.localSideChatParentId') IS NULL ELSE 0 END
        AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
            THEN COALESCE(json_extract(p.value, '$.archived'), 0) = 0
             AND COALESCE(json_extract(p.value, '$.remoteHost'), '') = ''
            ELSE 0 END
        """;

    private const string LocalPullRequestOwnerQuery = """
            SELECT t.thread_id FROM threads t
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE t.thread_id = $thread AND t.project_id = $project AND
            """ + " " + LocalPullRequestOwner;

    private static LocalIssueKey? LocalPullRequestKey(string url)
    {
        if (url.Length > 256 || url.Split('/') is not ["https:", "", "github.com", var owner, var repo, "pull", var number] ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute($"github.com/{owner}/{repo}") is not { } route ||
            !IsPullRequestNumber(number)) return null;
        return new(PullRequestTracker, route.Host, route.Path, number);
    }

    private static bool IsPullRequestNumber(string value) =>
        value.Length is > 0 and <= 10 && value[0] != '0' && value.All(char.IsAsciiDigit) &&
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    public bool SetLocalPullRequestLink(string projectId, string threadId, string url, bool linked)
    {
        if (LocalPullRequestKey(url) is not { } key) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        command.Transaction = transaction;
        command.CommandText = linked ? $"""
            INSERT INTO local_issue_thread_links (tracker, host_key, scope_key, issue_key, thread_id)
            SELECT $tracker, $host, $scope, $key, $thread WHERE EXISTS ({LocalPullRequestOwnerQuery})
            ON CONFLICT DO NOTHING;
            """ : $"""
            DELETE FROM local_issue_thread_links WHERE tracker = $tracker AND host_key = $host
              AND scope_key = $scope AND issue_key = $key AND thread_id = $thread AND EXISTS ({LocalPullRequestOwnerQuery});
            """;
        key.Bind(command);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$thread", threadId);
        if (command.ExecuteNonQuery() != 1) return false;

        // Only an actual linked-to-unlinked transition may create a dismissal.
        // Both identities change atomically, and relinking restores the hint.
        command.Parameters["$tracker"].Value = PullRequestDismissal;
        command.CommandText = linked ? """
            DELETE FROM local_issue_thread_links WHERE tracker = $tracker AND host_key = $host
              AND scope_key = $scope AND issue_key = $key AND thread_id = $thread;
            """ : """
            INSERT INTO local_issue_thread_links (tracker, host_key, scope_key, issue_key, thread_id)
            VALUES ($tracker, $host, $scope, $key, $thread)
            ON CONFLICT DO NOTHING;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    public bool IsLocalPullRequestDismissed(string projectId, string threadId, string url)
    {
        if (LocalPullRequestKey(url) is not { } key) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = $"""
            SELECT 1 FROM local_issue_thread_links WHERE tracker = $tracker AND host_key = $host
              AND scope_key = $scope AND issue_key = $key AND thread_id = $thread
              AND EXISTS ({LocalPullRequestOwnerQuery});
            """;
        (key with { Tracker = PullRequestDismissal }).Bind(command);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$thread", threadId);
        return command.ExecuteScalar() is not null;
    }

    public IReadOnlySet<string> FindLocalPullRequestThreadIds(string query, string? currentProject)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        // Bare numbers are ambiguous across checkouts. Only a complete URL can search
        // outside the active project; the palette additionally applies its normal scope.
        var key = query.StartsWith('#') && currentProject is { Length: > 0 } && IsPullRequestNumber(query[1..])
            ? new LocalIssueKey(PullRequestTracker, "github.com", "", query[1..]) : LocalPullRequestKey(query);
        if (key is not { } issue) return found;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = $"""
            SELECT l.thread_id FROM local_issue_thread_links l
            JOIN threads t ON t.thread_id = l.thread_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE l.tracker = $tracker AND l.host_key = $host AND l.issue_key = $key
              AND (l.scope_key = $scope OR ($scope = '' AND t.project_id = $project))
              AND {LocalPullRequestOwner};
            """;
        issue.Bind(command);
        command.Parameters.AddWithValue("$project", currentProject ?? "");
        using var rows = command.ExecuteReader();
        while (rows.Read()) found.Add(rows.GetString(0));
        return found;
    }

    // Separate passive same-project projection. Archived links remain visible
    // here only; never relax the existing picker/toggle/launch owner predicate.
    public LocalPullRequestLinkedThreadSummaries ReadLocalPullRequestLinkedThreadSummaries(string projectId, string url)
    {
        const int maximum = 100;
        if (projectId.Length is < 1 or > 200 || LocalPullRequestKey(url) is not { } key)
            return new([], false);
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT t.thread_id, t.title, COALESCE(u.is_settled,t.is_settled), COALESCE(u.is_archived,0),
                CASE WHEN length(CAST(u.archived_at AS BLOB)) <= 128 THEN u.archived_at END
            FROM local_issue_thread_links l
            JOIN threads t ON t.thread_id = l.thread_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE l.tracker = $tracker AND l.host_key = $host AND l.scope_key = $scope AND l.issue_key = $key
              AND t.project_id = $project COLLATE BINARY
              AND length(CAST(t.thread_id AS BLOB)) BETWEEN 1 AND 800
              AND length(CAST(t.title AS BLOB)) BETWEEN 1 AND 4096
              AND COALESCE(u.is_settled,t.is_settled) IN (0,1) AND COALESCE(u.is_archived,0) IN (0,1)
              AND CASE WHEN json_valid(t.payload_json) THEN
                  json_extract(t.payload_json, '$.threadId') = t.thread_id COLLATE BINARY
                  AND json_extract(t.payload_json, '$.projectId') = t.project_id COLLATE BINARY
                  AND json_extract(t.payload_json, '$.title') = t.title COLLATE BINARY
                  AND json_extract(t.payload_json, '$.localSideChatParentId') IS NULL
                  AND json_extract(t.payload_json, '$.importedConversation') IS NULL ELSE 0 END
              AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value) THEN
                  COALESCE(json_extract(p.value, '$.archived'),0) = 0
                  AND COALESCE(json_extract(p.value, '$.remoteHost'),'') = '' ELSE 0 END
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=t.thread_id)
              AND NOT EXISTS (SELECT 1 FROM thread_tags tag WHERE tag.thread_id=t.thread_id
                  AND instr(char(10) || COALESCE((SELECT value FROM app_settings
                      WHERE key='workspace.sidebar.hidden-thread-tags'),'') || char(10), char(10) || tag.tag || char(10)) > 0)
              AND NOT EXISTS (SELECT 1 FROM local_issue_thread_links x
                  WHERE x.tracker=$dismissed AND x.host_key=l.host_key AND x.scope_key=l.scope_key
                    AND x.issue_key=l.issue_key AND x.thread_id=l.thread_id)
            ORDER BY COALESCE(julianday(CASE WHEN json_valid(t.payload_json)
                THEN json_extract(t.payload_json, '$.lastActivityAt') END), julianDay(t.updated_at)) DESC,
                t.thread_id COLLATE BINARY
            LIMIT 201;
            """;
        key.Bind(command);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$dismissed", PullRequestDismissal);
        using var reader = command.ExecuteReader();
        var found = new List<LocalPullRequestLinkedThreadSummary>();
        var observed = 0;
        while (reader.Read())
        {
            if (++observed > 200) return new(found.AsReadOnly(), true);
            var title = reader.GetString(1);
            if (!SafeSummaryTitle(title)) continue;
            if (found.Count == maximum) return new(found.AsReadOnly(), true);
            if (title.Length > 256)
            {
                var length = char.IsHighSurrogate(title[254]) ? 254 : 255;
                title = title[..length] + "…";
            }
            var archived = reader.GetBoolean(3);
            DateTimeOffset? archivedAt = archived && !reader.IsDBNull(4) &&
                DateTimeOffset.TryParse(reader.GetString(4), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed) ? parsed.ToUniversalTime() : null;
            found.Add(new(reader.GetString(0), title, reader.GetBoolean(2), archived, archivedAt));
        }
        return new(found.AsReadOnly(), false);

        static bool SafeSummaryTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            var span = title.AsSpan();
            while (!span.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(span, out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
                    rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is
                        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                    return false;
                span = span[consumed..];
            }
            return true;
        }
    }

    // Projection for already displayed palette rows only. Selection and invocation
    // continue to use the existing exact match and link policies.
    public IReadOnlyList<LocalPullRequestPaletteLink> ReadLocalPullRequestPaletteLinks(
        string? query, string? currentProject, IReadOnlyList<string> displayedThreadIds)
    {
        if (query is { Length: > 256 } || displayedThreadIds.Count is < 1 or > 100 ||
            displayedThreadIds.Any(id => id.Length is < 1 or > 200) ||
            (query is null && string.IsNullOrEmpty(currentProject)))
            return [];

        // A null query projects passive badges for ordinary title results in the
        // active local project without changing or granting link search access.
        LocalIssueKey? key = query is null ? null :
            query.StartsWith('#') && currentProject is { Length: > 0 } && IsPullRequestNumber(query[1..])
                ? new LocalIssueKey(PullRequestTracker, "github.com", "", query[1..]) : LocalPullRequestKey(query);
        if (query is not null && key is null) return [];

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        var visible = new string[displayedThreadIds.Count];
        for (var i = 0; i < visible.Length; i++)
        {
            visible[i] = "$visible" + i.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(visible[i], displayedThreadIds[i]);
        }
        var visibleSlots = string.Join(",", visible);
        var match = key is null ? "t.project_id = $project" :
            "l.issue_key = $key AND (l.scope_key = $scope OR ($scope = '' AND t.project_id = $project))";
        command.CommandText = $"""
            SELECT l.thread_id,t.project_id,l.scope_key,l.issue_key
            FROM local_issue_thread_links l
            JOIN threads t ON t.thread_id = l.thread_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE l.tracker = $tracker AND l.host_key = $host AND {match}
              AND l.thread_id IN ({visibleSlots})
              AND {LocalPullRequestOwner}
            LIMIT 201;
            """;
        if (key is { } issue) issue.Bind(command);
        else
        {
            command.Parameters.AddWithValue("$tracker", PullRequestTracker);
            command.Parameters.AddWithValue("$host", "github.com");
        }
        command.Parameters.AddWithValue("$project", currentProject ?? "");
        using var rows = command.ExecuteReader();
        var found = new List<LocalPullRequestPaletteLink>();
        var observed = 0;
        while (rows.Read())
        {
            if (++observed > 200) return [];
            var scope = rows.GetString(2);
            var number = rows.GetString(3);
            if (ComposerPullRequestMatches.Repository.FromVerifiedRoute("github.com/" + scope) is { } repository &&
                IsPullRequestNumber(number) && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                found.Add(new(rows.GetString(0), rows.GetString(1), repository.Path, n));
        }
        return found;
    }

}
