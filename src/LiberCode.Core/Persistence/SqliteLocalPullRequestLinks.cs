using System.Globalization;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed record LocalPullRequestPaletteLink(string ThreadId, string ProjectId,
    string Repository, int Number);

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
