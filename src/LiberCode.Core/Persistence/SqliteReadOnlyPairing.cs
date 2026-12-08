using System.Text.Json;
using LiberCode.Core.Projects;
using LiberCode.Core.Sync;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record LocalGuestProjectAccess(string RegisteredLocation, Guid? Revision, bool Enabled);

public sealed partial class SqliteOrchestrationEngine
{
    private static string GuestProjectKey(string projectId) => "guest.local-project:" + projectId;

    public string? ReadRegisteredLocalGuestRoute(GuestThreadScope scope) => ReadLocalGuestProjectAccess(scope)?.RegisteredLocation;

    public LocalGuestProjectAccess? ReadLocalGuestProjectAccess(GuestThreadScope scope)
    {
        using var conn = OpenConnection();
        return ReadLocalGuestProjectAccess(conn, null, scope);
    }

    // Owner-only compare-and-swap. Reopening sharing always advances the revision; old leases cannot revive.
    public LocalGuestProjectAccess? TrySetLocalGuestProjectAccess(GuestThreadScope scope,
        LocalGuestProjectAccess expected, bool enabled)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var txn = conn.BeginTransaction();
            if (ReadLocalGuestProjectAccess(conn, txn, scope) is not { } current || current != expected) return null;
            if (current.Enabled == enabled) return current;
            var updated = current with { Enabled = enabled, Revision = Guid.NewGuid() };
            using var cmd = conn.CreateCommand();
            cmd.Transaction = txn;
            cmd.CommandText = """
                INSERT INTO app_settings(key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", GuestProjectKey(scope.ProjectId));
            cmd.Parameters.AddWithValue("$value", updated.Revision.Value.ToString("N") + (enabled ? ":1" : ":0"));
            cmd.ExecuteNonQuery();
            txn.Commit();
            return updated;
        }
    }

    private static LocalGuestProjectAccess? ReadLocalGuestProjectAccess(SqliteConnection conn, SqliteTransaction? txn,
        GuestThreadScope scope)
    {
        if (!ReadOnlyGuestPolicy.IsValidScope(scope) || scope.EnvironmentId != ReadOnlyDevicePairing.LocalEnvironmentId)
            return null;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = txn;
        cmd.CommandText = """
            SELECT location.value, config.value, policy.value
            FROM threads t
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
            LEFT JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
            LEFT JOIN app_settings policy ON policy.key = $policy
            LEFT JOIN thread_ui_state state ON state.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project AND COALESCE(state.is_archived, 0) = 0;
            """;
        cmd.Parameters.AddWithValue("$thread", scope.ThreadId);
        cmd.Parameters.AddWithValue("$project", scope.ProjectId);
        cmd.Parameters.AddWithValue("$policy", GuestProjectKey(scope.ProjectId));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || !Path.IsPathFullyQualified(reader.GetString(0))) return null;
        var location = reader.GetString(0);
        if (!reader.IsDBNull(1))
        {
            try
            {
                var project = JsonSerializer.Deserialize(reader.GetString(1), ProjectConfigurationJson.Default.ProjectConfiguration);
                if (project is not { Archived: false, RemoteHost: null or "" }) return null;
            }
            catch (JsonException) { return null; }
        }

        if (reader.IsDBNull(2)) return new(location, null, false);
        var raw = reader.GetString(2);
        return raw.Length == 34 && raw[32] == ':' && raw[33] is '0' or '1' &&
            Guid.TryParseExact(raw.AsSpan(0, 32), "N", out var revision) && revision != Guid.Empty
                ? new(location, revision, raw[33] == '1')
                : new(location, null, false);
    }
}
