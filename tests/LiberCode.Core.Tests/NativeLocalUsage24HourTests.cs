using System.Globalization;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class NativeLocalUsage24HourTests(ITestOutputHelper output)
{
    [Fact]
    public void ReadsExactlyTheMinuteAlignedTwentyFourHourWindowFromLocalSqlite()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-local-usage-24h-");
        var database = Path.Combine(directory.FullName, "usage.db");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var thread = store.CreateThread("fixture", "Fixture", "Local usage interval", model);
            var now = DateTimeOffset.UtcNow;
            var frozenClock = Instant("2026-08-11T12:37:42.123Z");
            var since = Instant("2026-08-10T12:37:00.000Z");
            var until = Instant("2026-08-11T12:37:00.000Z");
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            db.Open();
            // The interval is [since, until). These are ordinary local turn events,
            // not provider credentials, account telemetry, imported history or external data.
            Insert(since.AddTicks(-1), 10_000);
            Insert(since, 1_000);
            Insert(since.AddHours(12), 2_000);
            Insert(until.AddTicks(-1), 3_000);
            Insert(until, 20_000);
            Insert(frozenClock, 30_000);
            Insert(now.AddHours(-2), 40_000);
            Insert(now.AddDays(-2), 50_000);
            var before = Snapshot();

            // The old real reader only has the last-seven-days mode. Establish
            // its distinct behavior before making the same executable 24h assertion.
            Assert.True(now.AddDays(-7) > frozenClock, "fixture's frozen month must be outside current seven days");
            var sevenDays = store.ReadLocalUsage();
            Assert.Equal(new LocalUsageSummary(2, 2, 90_000), sevenDays);
            output.WriteLine("native local usage 24h preflight: exact frozen UTC edge events and separate real seven-day SQLite summary 2/90000 unchanged");
            var hourly = typeof(SqliteOrchestrationEngine).GetMethod("ReadLocalUsageLast24Hours",
                BindingFlags.Instance | BindingFlags.Public, binder: null, types: [typeof(DateTimeOffset)], modifiers: null);
            var summary = hourly is null ? sevenDays : (LocalUsageSummary)hourly.Invoke(store, [frozenClock])!;
            if (hourly is null && summary == sevenDays)
                output.WriteLine("native local usage 24h old outcome: the real local SQLite reader only returns the seven-day summary instead of the exact frozen 24h edges");
            Assert.True(summary == new LocalUsageSummary(3, 3, 6_000),
                "native local usage 24h red: the existing local SQLite usage reader must expose the exact minute-aligned 24-hour interval without counting its excluded edges");
            Assert.Equal(before, Snapshot());
            Assert.Equal(sevenDays, store.ReadLocalUsage());
            output.WriteLine("native local usage 24h accepted: 3 inside events total 6000ms, both outside edges excluded, prior 7d summary and SQLite rows unchanged");

            void Insert(DateTimeOffset occurredAt, long milliseconds)
            {
                using var command = db.CreateCommand();
                command.CommandText = """
                    INSERT INTO events(thread_id, event_type, occurred_at, payload_json) VALUES
                    ($thread, 'turn.completed', $at, $body)
                    """;
                command.Parameters.AddWithValue("$thread", thread.ThreadId);
                command.Parameters.AddWithValue("$at", occurredAt.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$body", System.Text.Json.JsonSerializer.Serialize(new { execution = new { started = true }, workLog = new { durationMilliseconds = milliseconds } }));
                Assert.Equal(1, command.ExecuteNonQuery());
            }
            string[] Snapshot()
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT occurred_at, payload_json FROM events WHERE thread_id=$thread AND event_type='turn.completed' ORDER BY occurred_at;";
                command.Parameters.AddWithValue("$thread", thread.ThreadId);
                using var reader = command.ExecuteReader();
                var rows = new List<string>();
                while (reader.Read()) rows.Add(reader.GetString(0) + "\n" + reader.GetString(1));
                Assert.Equal(8, rows.Count);
                return rows.ToArray();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    private static DateTimeOffset Instant(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
}
