using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public enum ProviderStartupPhase
{
    Starting = 0,
    WriteMayHaveStarted = 1,
    Accepted = 2,
    StoppedBeforeWrite = 3
}

public sealed record ProviderStartupReceipt(string ThreadId, string RunId, string Owner, string Route,
    int Attempt, ProviderStartupPhase Phase, int ProcessId, long ProcessStart, string OwnerMachine);

public sealed partial class SqliteOrchestrationEngine
{
    // This table contains only local ownership metadata, never a prompt, auth or
    // session-resume payload. An outstanding receipt is not a recovery queue.
    private const string ProviderStartupSchema = """
        CREATE TABLE IF NOT EXISTS provider_start_receipts (
            thread_id TEXT PRIMARY KEY NOT NULL,
            run_id TEXT NOT NULL UNIQUE,
            owner TEXT NOT NULL,
            route TEXT NOT NULL,
            attempt INTEGER NOT NULL CHECK(attempt BETWEEN 1 AND 2),
            phase INTEGER NOT NULL CHECK(phase BETWEEN 0 AND 3),
            process_id INTEGER NOT NULL,
            process_start INTEGER NOT NULL,
            owner_machine TEXT NOT NULL
        ) WITHOUT ROWID;
        """;

    public ProviderStartupReceipt? TryReserveProviderStartup(string threadId, string runId, string route)
    {
        if (threadId.Length is 0 or > 300 || threadId.Any(char.IsControl) ||
            !Guid.TryParseExact(runId, "N", out var id) || id == Guid.Empty ||
            route.Length != 64 || !route.All(char.IsAsciiHexDigit)) return null;
        var instance = StartupProcessIncarnation();
        var receipt = new ProviderStartupReceipt(threadId, runId, Guid.NewGuid().ToString("N"), route, 1,
            ProviderStartupPhase.Starting, Environment.ProcessId, instance.Start, instance.Machine);
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var write = connection.BeginTransaction(deferred: false);
            if (ReadProviderStartup(connection, write, threadId) is { } previous &&
                previous.Phase is ProviderStartupPhase.Starting or ProviderStartupPhase.StoppedBeforeWrite &&
                PreviousStartupProcessDefinitelyEnded(previous, instance.Machine))
                RetireProviderStartup(connection, write, previous);

            using var command = connection.CreateCommand();
            command.Transaction = write;
            command.CommandText = """
                INSERT INTO provider_start_receipts(thread_id, run_id, owner, route, attempt, phase,
                    process_id, process_start, owner_machine)
                SELECT $thread, $run, $owner, $route, $attempt, $phase, $pid, $processStart, $machine
                WHERE EXISTS (SELECT 1 FROM threads WHERE thread_id = $thread)
                  AND NOT EXISTS (SELECT 1 FROM thread_ui_state WHERE thread_id = $thread AND is_archived = 1)
                  AND NOT EXISTS (SELECT 1 FROM composer_queue WHERE thread_id = $thread AND claimed = 1)
                ON CONFLICT DO NOTHING;
                """;
            BindProviderStartup(command, receipt);
            command.Parameters.AddWithValue("$pid", receipt.ProcessId);
            command.Parameters.AddWithValue("$processStart", receipt.ProcessStart);
            command.Parameters.AddWithValue("$machine", receipt.OwnerMachine);
            var reserved = command.ExecuteNonQuery() == 1;
            write.Commit();
            return reserved ? receipt : null;
        }
    }

    public ProviderStartupReceipt? ReadProviderStartup(string threadId)
    {
        using var connection = OpenConnection();
        return ReadProviderStartup(connection, null, threadId);
    }

    private static ProviderStartupReceipt? ReadProviderStartup(SqliteConnection connection, SqliteTransaction? snapshot, string threadId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = snapshot;
        command.CommandText = """
            SELECT run_id, owner, route, attempt, phase, process_id, process_start, owner_machine
            FROM provider_start_receipts WHERE thread_id = $thread;
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        using var row = command.ExecuteReader();
        if (!row.Read()) return null;
        return new(threadId, row.GetString(0), row.GetString(1), row.GetString(2), row.GetInt32(3),
            (ProviderStartupPhase)row.GetInt32(4), row.GetInt32(5), row.GetInt64(6), row.GetString(7));
    }

    public ProviderStartupReceipt? TryAdvanceProviderStartup(ProviderStartupReceipt expected) =>
        expected is { Phase: ProviderStartupPhase.Starting, Attempt: 1 }
            ? TryChangeStartup(expected, expected with { Attempt = 2 })
            : null;

    public ProviderStartupReceipt? TryMarkProviderStartupWrite(ProviderStartupReceipt expected) =>
        expected.Phase == ProviderStartupPhase.Starting
            ? TryChangeStartup(expected, expected with { Phase = ProviderStartupPhase.WriteMayHaveStarted })
            : null;

    public ProviderStartupReceipt? TryAcknowledgeProviderStartup(ProviderStartupReceipt expected) =>
        expected.Phase == ProviderStartupPhase.WriteMayHaveStarted
            ? TryChangeStartup(expected, expected with { Phase = ProviderStartupPhase.Accepted })
            : null;

    public ProviderStartupReceipt? TryStopBeforeProviderStartupWrite(ProviderStartupReceipt expected) =>
        expected.Phase == ProviderStartupPhase.Starting
            ? TryChangeStartup(expected, expected with { Phase = ProviderStartupPhase.StoppedBeforeWrite })
            : null;

    // Only the transport can call this before it has entered SendAsync.
    // A failure, cancellation or ACK loss during SendAsync may not revoke it.
    public ProviderStartupReceipt? TryAbandonProviderStartupBeforePhysicalWrite(ProviderStartupReceipt expected) =>
        expected.Phase == ProviderStartupPhase.WriteMayHaveStarted
            ? TryChangeStartup(expected, expected with { Phase = ProviderStartupPhase.StoppedBeforeWrite })
            : null;

    private static bool HasProviderStartupFence(SqliteConnection connection, SqliteTransaction transaction, string threadId)
    {
        // Older workers can attach to schema v1 before the additive desktop
        // initialization. A missing table means no desktop receipt exists.
        using var schema = connection.CreateCommand();
        schema.Transaction = transaction;
        schema.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'provider_start_receipts';";
        return schema.ExecuteScalar() is long && ReadProviderStartup(connection, transaction, threadId) is not null;
    }

    private ProviderStartupReceipt? TryChangeStartup(ProviderStartupReceipt expected, ProviderStartupReceipt updated)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var write = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = write;
            command.CommandText = """
                UPDATE provider_start_receipts SET attempt = $nextAttempt, phase = $nextPhase
                WHERE thread_id = $thread AND run_id = $run AND owner = $owner AND route = $route
                  AND attempt = $attempt AND phase = $phase
                  AND ($nextPhase <> 1 OR (EXISTS (SELECT 1 FROM threads WHERE thread_id = $thread)
                   AND NOT EXISTS (SELECT 1 FROM thread_ui_state WHERE thread_id = $thread AND is_archived = 1)));
                """;
            BindProviderStartup(command, expected);
            command.Parameters.AddWithValue("$nextAttempt", updated.Attempt);
            command.Parameters.AddWithValue("$nextPhase", (int)updated.Phase);
            var changed = command.ExecuteNonQuery() == 1;
            write.Commit();
            return changed ? updated : null;
        }
    }

    public bool TryReleaseUndeliveredProviderStartup(ProviderStartupReceipt expected)
    {
        if (expected.Phase is not (ProviderStartupPhase.Starting or ProviderStartupPhase.StoppedBeforeWrite)) return false;
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var write = connection.BeginTransaction(deferred: false);
            var released = RetireProviderStartup(connection, write, expected);
            write.Commit();
            return released;
        }
    }

    private static bool RetireProviderStartup(SqliteConnection connection, SqliteTransaction transaction,
        ProviderStartupReceipt exact)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM provider_start_receipts
            WHERE thread_id = $thread AND run_id = $run AND owner = $owner AND route = $route
              AND attempt = $attempt AND phase = $phase;
            """;
        BindProviderStartup(command, exact);
        return command.ExecuteNonQuery() == 1;
    }

    private static (long Start, string Machine) StartupProcessIncarnation()
    {
        var machine = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Environment.MachineName + "\0" + Environment.UserName)));
        try
        {
            using var process = Process.GetCurrentProcess();
            return (process.StartTime.ToUniversalTime().Ticks, machine);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return (0, machine);
        }
    }

    private static bool PreviousStartupProcessDefinitelyEnded(ProviderStartupReceipt previous, string machine)
    {
        // Timestamps here identify a process incarnation; they are never an
        // expiry or evidence that a still-unknown request can be replayed.
        if (previous.OwnerMachine != machine || previous.ProcessStart <= 0 || previous.ProcessId <= 0 ||
            previous.ProcessId == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById(previous.ProcessId);
            return process.HasExited || process.StartTime.ToUniversalTime().Ticks != previous.ProcessStart;
        }
        catch (ArgumentException) { return true; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return false; }
    }

    private static void BindProviderStartup(SqliteCommand command, ProviderStartupReceipt exact)
    {
        command.Parameters.AddWithValue("$thread", exact.ThreadId);
        command.Parameters.AddWithValue("$run", exact.RunId);
        command.Parameters.AddWithValue("$owner", exact.Owner);
        command.Parameters.AddWithValue("$route", exact.Route);
        command.Parameters.AddWithValue("$attempt", exact.Attempt);
        command.Parameters.AddWithValue("$phase", (int)exact.Phase);
    }
}
