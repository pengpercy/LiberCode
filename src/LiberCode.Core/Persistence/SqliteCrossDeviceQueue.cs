using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record CrossDeviceQueueScope(string Account, string Workspace, string Draft, string Revision);
public enum CrossDeviceQueueState { Queued, Reserved, InFlight, Succeeded, Failed, Uncertain }
public sealed record CrossDeviceQueueReceipt(Guid RequestId, CrossDeviceQueueState State);
public sealed record CrossDeviceQueueLease(Guid RequestId, Guid Token, string ClientId);

/// <summary>
/// Local durable coordination, not authentication or outbound dispatch. Only a trusted host
/// may construct a scope, from its resolved account, workspace and immutable draft revision.
/// Never pass identity fields from a guest request straight to this service.
/// </summary>
public sealed class SqliteCrossDeviceQueue
{
    private readonly string _connectionString;
    private readonly TimeProvider _time;

    internal SqliteCrossDeviceQueue(string connectionString, TimeProvider time)
    {
        _connectionString = connectionString;
        _time = time;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS cross_device_queue_v1 (
                account TEXT NOT NULL, workspace TEXT NOT NULL, draft TEXT NOT NULL, revision TEXT NOT NULL,
                request TEXT NOT NULL, state INTEGER NOT NULL CHECK (state BETWEEN 0 AND 5),
                lease TEXT, holder TEXT, until_ms INTEGER,
                PRIMARY KEY (account, workspace, draft, revision, request)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public CrossDeviceQueueReceipt Enqueue(CrossDeviceQueueScope scope, Guid request)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = Command(conn, tx, scope, request, """
            INSERT INTO cross_device_queue_v1(account, workspace, draft, revision, request, state)
            VALUES ($account, $workspace, $draft, $revision, $request, 0)
            ON CONFLICT DO NOTHING;
            """);
        cmd.ExecuteNonQuery();
        Expire(conn, tx, scope, request);
        using var read = Command(conn, tx, scope, request, Select);
        var result = Receipt(request, read.ExecuteScalar())!;
        tx.Commit();
        return result;
    }

    public CrossDeviceQueueReceipt? Read(CrossDeviceQueueScope scope, Guid request)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction(deferred: false);
        Expire(conn, tx, scope, request);
        using var read = Command(conn, tx, scope, request, Select);
        var result = Receipt(request, read.ExecuteScalar());
        tx.Commit();
        return result;
    }

    private void Expire(SqliteConnection conn, SqliteTransaction tx, CrossDeviceQueueScope scope, Guid request)
    {
        // Never-started work may return to the queue. Potentially started
        // work drops its spinner but retains the exact late-receipt authority.
        using var expire = Command(conn, tx, scope, request, Update("""
            SET state = CASE WHEN state = 1 THEN 0 ELSE 5 END,
                lease = CASE WHEN state = 1 THEN NULL ELSE lease END,
                holder = CASE WHEN state = 1 THEN NULL ELSE holder END,
                until_ms = NULL
            WHERE {scope} AND state IN (1, 2) AND until_ms <= $now;
            """));
        expire.Parameters.AddWithValue("$now", Now());
        expire.ExecuteNonQuery();
    }

    public CrossDeviceQueueLease? Reserve(CrossDeviceQueueScope scope, Guid request, string clientId, TimeSpan duration)
    {
        Validate(clientId);
        var token = Guid.NewGuid();
        var changed = Change(scope, new(request, token, clientId), duration, Update("""
            SET state = 1, lease = $token, holder = $holder, until_ms = $until
            WHERE {scope} AND (state = 0 OR (state = 1 AND until_ms <= $now));
            """));
        return changed ? new(request, token, clientId) : null;
    }

    // Call once and succeed before any dispatch. Losing this acknowledgment
    // never grants another attempt; only a never-started reservation may be taken over.
    public bool TryBegin(CrossDeviceQueueScope scope, CrossDeviceQueueLease lease, TimeSpan receiptDeadline) =>
        Change(scope, lease, receiptDeadline, Update("""
            SET state = 2, until_ms = $until
            WHERE {scope} AND lease = $token AND holder = $holder AND state = 1 AND until_ms > $now;
            """));

    // Do not infer failure from a disconnect. An exact original worker may
    // reconcile a late authoritative outcome, even after the receipt became uncertain.
    public bool TryComplete(CrossDeviceQueueScope scope, CrossDeviceQueueLease lease, bool succeeded) =>
        Change(scope, lease, null, Update("""
            SET state = $terminal, until_ms = NULL
            WHERE {scope} AND lease = $token AND holder = $holder AND state IN (2, 5);
            """), succeeded ? CrossDeviceQueueState.Succeeded : CrossDeviceQueueState.Failed);

    public bool TryRelease(CrossDeviceQueueScope scope, CrossDeviceQueueLease lease) =>
        Change(scope, lease, null, Update("""
            SET state = 0, lease = NULL, holder = NULL, until_ms = NULL
            WHERE {scope} AND lease = $token AND holder = $holder AND state = 1 AND until_ms > $now;
            """));

    private bool Change(CrossDeviceQueueScope scope, CrossDeviceQueueLease lease, TimeSpan? duration, string sql,
        CrossDeviceQueueState? state = null)
    {
        Validate(lease.ClientId);
        if (lease.Token == Guid.Empty) throw new ArgumentException("A nonempty lease is required.", nameof(lease));
        if (duration is { } value && (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromHours(24)))
            throw new ArgumentOutOfRangeException(nameof(duration));
        using var conn = Open();
        using var cmd = Command(conn, null, scope, lease.RequestId, sql);
        var now = Now();
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$token", lease.Token.ToString("N"));
        cmd.Parameters.AddWithValue("$holder", lease.ClientId);
        if (duration is { } lifetime) cmd.Parameters.AddWithValue("$until", now + (long)lifetime.TotalMilliseconds);
        if (state is { } terminal) cmd.Parameters.AddWithValue("$terminal", (int)terminal);
        return cmd.ExecuteNonQuery() == 1;
    }

    private static CrossDeviceQueueReceipt? Receipt(Guid id, object? value) =>
        value is long state ? new(id, (CrossDeviceQueueState)state) : null;

    private const string Predicate = "account = $account AND workspace = $workspace AND draft = $draft AND revision = $revision AND request = $request";
    private const string Select = "SELECT state FROM cross_device_queue_v1 WHERE " + Predicate + ";";
    private static string Update(string statement) => "UPDATE cross_device_queue_v1 " +
        statement.Replace("{scope}", Predicate, StringComparison.Ordinal);

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction? tx, CrossDeviceQueueScope scope, Guid request, string sql)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Validate(scope.Account);
        Validate(scope.Workspace);
        Validate(scope.Draft);
        Validate(scope.Revision);
        if (request == Guid.Empty) throw new ArgumentException("A nonempty request is required.", nameof(request));
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$account", scope.Account);
        cmd.Parameters.AddWithValue("$workspace", scope.Workspace);
        cmd.Parameters.AddWithValue("$draft", scope.Draft);
        cmd.Parameters.AddWithValue("$revision", scope.Revision);
        cmd.Parameters.AddWithValue("$request", request.ToString("N"));
        return cmd;
    }

    private static void Validate(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
            throw new ArgumentException("A valid, bounded host-resolved identity is required.");
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        try { conn.Open(); return conn; }
        catch { conn.Dispose(); throw; }
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();
}

public sealed partial class SqliteOrchestrationEngine
{
    public SqliteCrossDeviceQueue OpenCrossDeviceQueue(TimeProvider? clock = null) =>
        new(_connectionString, clock ?? TimeProvider.System);
}
