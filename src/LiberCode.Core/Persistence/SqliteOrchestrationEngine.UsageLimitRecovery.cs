using System.Globalization;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record UsageLimitRecoveryState(bool? AutoResume = null, bool Consumed = false, bool SnoozeConfigured = false);

public sealed partial class SqliteOrchestrationEngine
{
    private const string UsageLimitRecoverySchema = """
        CREATE TABLE IF NOT EXISTS usage_limit_recovery (
            thread_id TEXT NOT NULL,
            source_turn_id TEXT NOT NULL,
            reset_utc_ticks INTEGER NOT NULL,
            auto_resume INTEGER,
            consumed INTEGER NOT NULL DEFAULT 0,
            snooze_configured INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (thread_id, source_turn_id, reset_utc_ticks)
        ) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS cleanup_deleted_usage_limit_recovery
        AFTER DELETE ON threads
        BEGIN
            DELETE FROM usage_limit_recovery WHERE thread_id = OLD.thread_id;
        END;
        """;

    public UsageLimitRecoveryState ReadUsageLimitRecovery(UsageLimitRecoveryCandidate candidate)
    {
        using var conn = OpenConnection();
        return ReadUsageLimitRecovery(conn, null, candidate);
    }

    public bool TrySetUsageLimitAutoResume(UsageLimitRecoveryCandidate candidate, bool enabled, DateTimeOffset now) =>
        UpdateUsageLimitRecovery(candidate, now, enabled ? RecoveryWrite.Enable : RecoveryWrite.Disable);

    public bool TryMarkUsageLimitSnooze(UsageLimitRecoveryCandidate candidate, DateTimeOffset now, bool allowRearm = false) =>
        UpdateUsageLimitRecovery(candidate, now, allowRearm ? RecoveryWrite.SnoozeAgain : RecoveryWrite.Snooze);

    public bool TryWakeUsageLimitSnooze(UsageLimitRecoveryCandidate candidate, DateTimeOffset now) =>
        UpdateUsageLimitRecovery(candidate, now, RecoveryWrite.Wake);

    public bool TryClaimUsageLimitRecovery(UsageLimitRecoveryCandidate candidate, DateTimeOffset now, bool globalAutoResume) =>
        UpdateUsageLimitRecovery(candidate, now, RecoveryWrite.Claim, globalAutoResume);

    private bool UpdateUsageLimitRecovery(UsageLimitRecoveryCandidate candidate, DateTimeOffset now,
        RecoveryWrite write, bool globalAutoResume = false)
    {
        var snoozeWrite = write is RecoveryWrite.Snooze or RecoveryWrite.SnoozeAgain;
        if ((write == RecoveryWrite.Claim && now < candidate.ResetAt) ||
            (snoozeWrite && now >= candidate.ResetAt) ||
            (write is RecoveryWrite.Enable or RecoveryWrite.Disable or RecoveryWrite.Claim && candidate.Anchor is null)) return false;

        lock (_sync)
        {
            using var conn = OpenConnection();
            // Like snooze expiry, timer housekeeping must not stall the UI on a busy DB.
            conn.DefaultTimeout = 1;
            if (write == RecoveryWrite.Claim)
            {
                // Protect the at-most-once receipt before any caller can start external work,
                // even if the app or OS stops before a continuation can be recorded.
                using var durable = conn.CreateCommand();
                durable.CommandText = "PRAGMA synchronous = FULL;";
                durable.ExecuteNonQuery();
            }
            using var tx = conn.BeginTransaction(deferred: false);
            if (LoadThreadInternal(conn, tx, candidate.ThreadId) is not { } thread ||
                UsageLimitRecoveryPolicy.GetCandidate(thread, now) != candidate)
                return false;

            string? snoozedUntil;
            using (var ui = conn.CreateCommand())
            {
                ui.Transaction = tx;
                ui.CommandText = "SELECT is_archived, is_settled, snoozed_until FROM thread_ui_state WHERE thread_id = $id;";
                ui.Parameters.AddWithValue("$id", candidate.ThreadId);
                using var reader = ui.ExecuteReader();
                if (reader.Read())
                {
                    if (reader.GetBoolean(0) || reader.GetBoolean(1)) return false;
                    snoozedUntil = reader.IsDBNull(2) ? null : reader.GetString(2);
                }
                else snoozedUntil = null;
            }
            var parseableSnooze = DateTimeOffset.TryParse(snoozedUntil, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var deadline);
            var activeSnooze = snoozedUntil is not null && (!parseableSnooze || deadline > now);
            var previous = ReadUsageLimitRecovery(conn, tx, candidate);
            if (write == RecoveryWrite.Wake)
            {
                if (!previous.SnoozeConfigured || !parseableSnooze || deadline != candidate.ResetAt) return false;
                using var wake = conn.CreateCommand();
                wake.Transaction = tx;
                wake.CommandText = "UPDATE thread_ui_state SET snoozed_until = NULL WHERE thread_id = $id AND snoozed_until = $deadline;";
                wake.Parameters.AddWithValue("$id", candidate.ThreadId);
                wake.Parameters.AddWithValue("$deadline", snoozedUntil!);
                if (wake.ExecuteNonQuery() != 1) return false;
                tx.Commit();
                return true;
            }
            if (previous.Consumed) return false;
            var next = write switch
            {
                RecoveryWrite.Enable => previous with { AutoResume = true },
                RecoveryWrite.Disable => previous with { AutoResume = false },
                RecoveryWrite.Snooze or RecoveryWrite.SnoozeAgain
                    when !activeSnooze && (!previous.SnoozeConfigured || write == RecoveryWrite.SnoozeAgain)
                    => previous with { SnoozeConfigured = true },
                RecoveryWrite.Claim when !activeSnooze && (previous.AutoResume ?? globalAutoResume) => previous with { Consumed = true },
                _ => previous
            };
            if (next == previous && !(write == RecoveryWrite.SnoozeAgain && !activeSnooze))
                return write is RecoveryWrite.Enable or RecoveryWrite.Disable;

            using var save = conn.CreateCommand();
            save.Transaction = tx;
            save.CommandText = """
                INSERT INTO usage_limit_recovery
                    (thread_id, source_turn_id, reset_utc_ticks, auto_resume, consumed, snooze_configured)
                VALUES ($thread, $turn, $reset, $resume, $consumed, $snooze)
                ON CONFLICT(thread_id, source_turn_id, reset_utc_ticks) DO UPDATE SET
                    auto_resume = excluded.auto_resume,
                    consumed = excluded.consumed,
                    snooze_configured = excluded.snooze_configured;
                """;
            BindRecoveryIdentity(save, candidate);
            save.Parameters.AddWithValue("$resume", (object?)next.AutoResume ?? DBNull.Value);
            save.Parameters.AddWithValue("$consumed", next.Consumed);
            save.Parameters.AddWithValue("$snooze", next.SnoozeConfigured);
            save.ExecuteNonQuery();

            if (snoozeWrite)
            {
                using var snooze = conn.CreateCommand();
                snooze.Transaction = tx;
                snooze.CommandText = """
                    INSERT INTO thread_ui_state (thread_id, is_pinned, is_settled, is_archived, snoozed_until, auto_settle)
                    VALUES ($id, $pinned, 0, 0, $deadline, 1)
                    ON CONFLICT(thread_id) DO UPDATE SET snoozed_until = excluded.snoozed_until;
                    """;
                snooze.Parameters.AddWithValue("$id", candidate.ThreadId);
                snooze.Parameters.AddWithValue("$pinned", thread.IsPinned);
                snooze.Parameters.AddWithValue("$deadline", candidate.ResetAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                snooze.ExecuteNonQuery();
            }
            tx.Commit();
            return true;
        }
    }

    private static UsageLimitRecoveryState ReadUsageLimitRecovery(SqliteConnection conn, SqliteTransaction? tx,
        UsageLimitRecoveryCandidate candidate)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT auto_resume, consumed, snooze_configured FROM usage_limit_recovery
            WHERE thread_id = $thread AND source_turn_id = $turn AND reset_utc_ticks = $reset;
            """;
        BindRecoveryIdentity(cmd, candidate);
        using var reader = cmd.ExecuteReader();
        return reader.Read()
            ? new(reader.IsDBNull(0) ? null : reader.GetBoolean(0), reader.GetBoolean(1), reader.GetBoolean(2))
            : new();
    }

    private static void BindRecoveryIdentity(SqliteCommand cmd, UsageLimitRecoveryCandidate candidate)
    {
        cmd.Parameters.AddWithValue("$thread", candidate.ThreadId);
        cmd.Parameters.AddWithValue("$turn", candidate.SourceTurnId);
        cmd.Parameters.AddWithValue("$reset", candidate.ResetAt.UtcTicks);
    }

    private enum RecoveryWrite { Enable, Disable, Snooze, SnoozeAgain, Wake, Claim }
}
