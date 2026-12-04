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
            var due = new List<(string Id, string StoredDeadline)>();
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
                        due.Add((rows.GetString(0), raw));
                }
            }

            using var clear = conn.CreateCommand();
            clear.Transaction = tx;
            clear.CommandText = "UPDATE thread_ui_state SET snoozed_until = NULL WHERE thread_id = $id AND snoozed_until = $deadline;";
            var id = clear.Parameters.Add("$id", SqliteType.Text);
            var previous = clear.Parameters.Add("$deadline", SqliteType.Text);
            var changed = 0;
            foreach (var deadline in due)
            {
                id.Value = deadline.Id;
                previous.Value = deadline.StoredDeadline;
                changed += clear.ExecuteNonQuery();
            }
            tx.Commit();
            return changed;
        }
    }
}
