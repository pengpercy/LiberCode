using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Automation;

public sealed record ScheduledWebhookEndpoint(string EndpointId, string TaskId, string DefinitionVersion,
    string? FilterPath = null, string? FilterValue = null);

public sealed record ScheduledWebhookDelivery(DateTimeOffset ReceivedAt, string Status);

/// <summary>Stores endpoint identifiers and replay receipts, never key material or request bodies.</summary>
public sealed class ScheduledWebhookStore
{
    private const int RetentionSeconds = 24 * 60 * 60;
    private const int ClockRollbackToleranceSeconds = 5 * 60;
    private const int MaxReceipts = 4096;
    private const int MaxEndpoints = 2048; // Includes disabled tombstones; IDs cannot be recycled.
    private readonly string _connectionString;

    public ScheduledWebhookStore(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 3 }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS scheduled_webhook_endpoints (
                endpoint_id TEXT PRIMARY KEY NOT NULL,
                task_id TEXT NOT NULL,
                definition_version TEXT NOT NULL,
                filter_path TEXT,
                filter_value TEXT,
                enabled INTEGER NOT NULL CHECK(enabled IN (0, 1))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS scheduled_webhook_active_task
                ON scheduled_webhook_endpoints(task_id) WHERE enabled = 1;
            CREATE TABLE IF NOT EXISTS scheduled_webhook_deliveries (
                endpoint_id TEXT NOT NULL,
                receipt_hash TEXT NOT NULL,
                received_at INTEGER NOT NULL,
                status TEXT NOT NULL,
                PRIMARY KEY(endpoint_id, receipt_hash)
            );
            CREATE INDEX IF NOT EXISTS scheduled_webhook_deliveries_time
                ON scheduled_webhook_deliveries(received_at);
            CREATE TABLE IF NOT EXISTS scheduled_webhook_clock (
                singleton INTEGER PRIMARY KEY CHECK(singleton = 1),
                newest INTEGER NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    public bool Create(ScheduledWebhookEndpoint endpoint)
    {
        if (!Valid(endpoint)) return false;
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!Insert(connection, transaction, endpoint)) return false;
        transaction.Commit();
        return true;
    }

    public bool Rotate(string currentEndpointId, ScheduledWebhookEndpoint replacement)
    {
        if (!EndpointId(currentEndpointId) || !Valid(replacement) || currentEndpointId == replacement.EndpointId)
            return false;
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE scheduled_webhook_endpoints SET enabled = 0
            WHERE endpoint_id = $old AND task_id = $task AND enabled = 1;
            """;
        command.Parameters.AddWithValue("$old", currentEndpointId);
        command.Parameters.AddWithValue("$task", replacement.TaskId);
        if (command.ExecuteNonQuery() != 1 || !Insert(connection, transaction, replacement)) return false;
        transaction.Commit();
        return true;
    }

    public bool Disable(string endpointId)
    {
        if (!EndpointId(endpointId)) return false;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE scheduled_webhook_endpoints SET enabled = 0 WHERE endpoint_id = $id AND enabled = 1;";
        command.Parameters.AddWithValue("$id", endpointId);
        return command.ExecuteNonQuery() == 1;
    }

    public IReadOnlyList<string> RetireDeletedDefinition(DeletedScheduleWebhook removed)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction(deferred: false);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$task", removed.TaskId);
        cmd.Parameters.AddWithValue("$version", removed.DefinitionVersion);
        const string predicate = "task_id = $task AND definition_version = $version";
        cmd.CommandText = "SELECT endpoint_id FROM scheduled_webhook_endpoints WHERE " + predicate;
        var endpoints = new List<string>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) endpoints.Add(reader.GetString(0));
        cmd.CommandText = "UPDATE scheduled_webhook_endpoints SET enabled = 0 WHERE " + predicate + ";" +
            "DELETE FROM scheduled_webhook_deliveries WHERE endpoint_id IN (SELECT endpoint_id " +
            "FROM scheduled_webhook_endpoints WHERE " + predicate + ");";
        cmd.ExecuteNonQuery();
        tx.Commit();
        // Disabled IDs remain reserved so an old public endpoint is never reused.
        return endpoints;
    }

    public ScheduledWebhookEndpoint? Find(string endpointId)
    {
        if (!EndpointId(endpointId)) return null;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT endpoint_id, task_id, definition_version, filter_path, filter_value
            FROM scheduled_webhook_endpoints WHERE endpoint_id = $id AND enabled = 1;
            """;
        command.Parameters.AddWithValue("$id", endpointId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadEndpoint(reader) : null;
    }

    public IReadOnlyList<ScheduledWebhookEndpoint> List()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT endpoint_id, task_id, definition_version, filter_path, filter_value
            FROM scheduled_webhook_endpoints WHERE enabled = 1 ORDER BY task_id, endpoint_id;
            """;
        using var reader = command.ExecuteReader();
        var endpoints = new List<ScheduledWebhookEndpoint>();
        while (reader.Read()) endpoints.Add(ReadEndpoint(reader));
        return endpoints;
    }

    /// <summary>Records an already authenticated, filtered delivery; callers still revalidate its exact task definition.</summary>
    public bool TryAccept(string endpointId, string deliveryId, DateTimeOffset now)
    {
        if (!EndpointId(endpointId) || !DeliveryId(deliveryId)) return false;
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT newest FROM scheduled_webhook_clock WHERE singleton = 1;";
        var timestamp = now.ToUnixTimeSeconds();
        if (command.ExecuteScalar() is long newest && timestamp < newest - ClockRollbackToleranceSeconds)
            return false;

        command.CommandText = "DELETE FROM scheduled_webhook_deliveries WHERE received_at < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", timestamp - RetentionSeconds);
        command.ExecuteNonQuery();
        command.Parameters.Clear();
        command.CommandText = """
            INSERT OR IGNORE INTO scheduled_webhook_deliveries(endpoint_id, receipt_hash, received_at, status)
            SELECT $id, $hash, $now, 'accepted'
            WHERE EXISTS(SELECT 1 FROM scheduled_webhook_endpoints WHERE endpoint_id = $id AND enabled = 1)
                AND (SELECT count(*) FROM scheduled_webhook_deliveries) < $max;
            """;
        command.Parameters.AddWithValue("$id", endpointId);
        command.Parameters.AddWithValue("$hash", Hash(deliveryId));
        command.Parameters.AddWithValue("$now", timestamp);
        command.Parameters.AddWithValue("$max", MaxReceipts);
        if (command.ExecuteNonQuery() != 1) return false;
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$now", timestamp);
        command.CommandText = """
            INSERT INTO scheduled_webhook_clock(singleton, newest) VALUES (1, $now)
            ON CONFLICT(singleton) DO UPDATE SET newest = max(newest, excluded.newest);
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }

    public bool Finish(string endpointId, string deliveryId, string outcome)
    {
        if (!EndpointId(endpointId) || !DeliveryId(deliveryId) ||
            outcome is not ("completed" or "failed" or "interrupted" or "denied" or "stale" or "skipped" or "blocked"))
            return false;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE scheduled_webhook_deliveries SET status = $status
            WHERE endpoint_id = $id AND receipt_hash = $hash AND status = 'accepted';
            """;
        command.Parameters.AddWithValue("$status", outcome);
        command.Parameters.AddWithValue("$id", endpointId);
        command.Parameters.AddWithValue("$hash", Hash(deliveryId));
        return command.ExecuteNonQuery() == 1;
    }

    public IReadOnlyList<ScheduledWebhookDelivery> ListDeliveries(string endpointId)
    {
        if (!EndpointId(endpointId)) return [];
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT received_at, status FROM scheduled_webhook_deliveries
            WHERE endpoint_id = $id ORDER BY received_at DESC, rowid DESC LIMIT 20;
            """;
        command.Parameters.AddWithValue("$id", endpointId);
        using var reader = command.ExecuteReader();
        var result = new List<ScheduledWebhookDelivery>();
        while (reader.Read()) result.Add(new(DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)), reader.GetString(1)));
        return result;
    }

    private static bool Insert(SqliteConnection connection, SqliteTransaction transaction, ScheduledWebhookEndpoint endpoint)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO scheduled_webhook_endpoints(endpoint_id, task_id, definition_version, filter_path, filter_value, enabled)
            SELECT $id, $task, $version, $path, $value, 1
            WHERE (SELECT count(*) FROM scheduled_webhook_endpoints) < $max;
            """;
        command.Parameters.AddWithValue("$id", endpoint.EndpointId);
        command.Parameters.AddWithValue("$task", endpoint.TaskId);
        command.Parameters.AddWithValue("$version", endpoint.DefinitionVersion);
        command.Parameters.AddWithValue("$path", (object?)endpoint.FilterPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$value", (object?)endpoint.FilterValue ?? DBNull.Value);
        command.Parameters.AddWithValue("$max", MaxEndpoints);
        return command.ExecuteNonQuery() == 1;
    }

    private static bool Valid(ScheduledWebhookEndpoint? endpoint) =>
        endpoint is not null && EndpointId(endpoint.EndpointId) &&
        endpoint.TaskId is { Length: > 0 and <= 256 } && endpoint.TaskId == endpoint.TaskId.Trim() &&
        !endpoint.TaskId.Any(char.IsControl) && Token(endpoint.DefinitionVersion, 128) &&
        ScheduledWebhookFilter.IsValid(endpoint.FilterPath, endpoint.FilterValue);

    private static bool EndpointId(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool DeliveryId(string? value) =>
        value is { Length: > 0 and <= ScheduledWebhookAuthentication.MaximumDeliveryIdLength } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool Token(string? value, int max) => value is { Length: > 0 } && value.Length <= max &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string Hash(string deliveryId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deliveryId)));

    private static ScheduledWebhookEndpoint ReadEndpoint(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4));

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }
}
