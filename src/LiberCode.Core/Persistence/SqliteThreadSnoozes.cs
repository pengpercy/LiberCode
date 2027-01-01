using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Clears elapsed deadlines without changing any other thread UI state.</summary>
    public int ExpireThreadSnoozes(DateTimeOffset now)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            // Expiry can run from the UI timer. Do not wait out SQLite's
            // ordinary 30-second busy timeout on an automatic housekeeping write.
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            var due = new List<(string Id, string StoredDeadline, DateTimeOffset Deadline)>();
            using (var read = conn.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT thread_id, snoozed_until FROM thread_ui_state WHERE snoozed_until IS NOT NULL;";
                using var rows = read.ExecuteReader();
                while (rows.Read())
                {
                    var raw = rows.GetString(1);
                    if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var deadline) &&
                        deadline <= now)
                        due.Add((rows.GetString(0), raw, deadline));
                }
            }

            using var clear = conn.CreateCommand();
            clear.Transaction = tx;
            clear.CommandText = "UPDATE thread_ui_state SET snoozed_until = NULL WHERE thread_id = $id AND snoozed_until = $deadline;";
            var id = clear.Parameters.Add("$id", SqliteType.Text);
            var previous = clear.Parameters.Add("$deadline", SqliteType.Text);
            var changed = 0;
            // Keep the ordinary disabled expiry path independent of optional
            // observation storage; inspect the policy once for this transaction.
            var observeWake = due.Count > 0 &&
                TryReadAutoSettleSetting(conn, tx, AutoSettlePolicy.SettingKey, 256, out var policyRaw) &&
                AutoSettlePolicy.TryRead(policyRaw, out var policy) && policy.Enabled;
            foreach (var deadline in due)
            {
                // Observe the exact pending native snooze before clearing it. A
                // legacy, untracked or otherwise excluded snooze still expires
                // normally; expiry alone cannot manufacture eligibility.
                var witness = observeWake
                    ? ReadAutoSettlePendingSnooze(conn, tx, deadline.Id, deadline.StoredDeadline) : null;
                id.Value = deadline.Id;
                previous.Value = deadline.StoredDeadline;
                var cleared = clear.ExecuteNonQuery();
                changed += cleared;
                if (cleared == 1 && witness is { } pending)
                {
                    // A delayed timer uses the actual original deadline rather
                    // than treating housekeeping latency as user inactivity.
                    // Failed promotion leaves the owner conservatively excluded.
                    TryRecordAutoSettleSnoozeWake(conn, tx, pending, deadline.Deadline.ToUniversalTime());
                }
            }
            tx.Commit();
            return changed;
        }
    }
}
