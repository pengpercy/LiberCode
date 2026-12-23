using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalUsage24HourBoundaryTests
{
    [Fact]
    public void EquivalentOffsetClocksExcludeTheLastPartialMinuteAndCountOnlyLocalCompletedEvents()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-local-usage-24h-boundary-");
        var database = Path.Combine(directory.FullName, "usage.db");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
            var thread = store.CreateThread("fixture", "Fixture", "Local activity boundaries", model);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            db.Open();
            var reference = DateTimeOffset.Parse("2026-08-11T20:37:42.123+08:00", CultureInfo.InvariantCulture);
            var start = DateTimeOffset.Parse("2026-08-10T12:37:00Z", CultureInfo.InvariantCulture).ToUniversalTime();
            var end = start.AddHours(24);
            Insert(start, """{"execution":{"started":true},"workLog":{"durationMilliseconds":100}}""");
            Insert(start.AddMinutes(1), """{"execution":{"started":true}}""");
            Insert(end.AddTicks(-1), """{"execution":{"started":true},"workLog":{"durationMilliseconds":-3}}""");
            Insert(start.AddHours(1), """{"execution":{"started":false},"workLog":{"durationMilliseconds":999}}""");
            Insert(start.AddHours(2), "{");
            Insert(start.AddHours(3), """{"execution":{"started":true},"workLog":{"durationMilliseconds":999}}""", "turn.imported");
            Insert(start.AddTicks(-1), "{");
            Insert(end, "{");
            Insert(reference.ToUniversalTime(), """{"execution":{"started":true},"workLog":{"durationMilliseconds":999}}""");
            var expected = new LocalUsageSummary(3, 1, 100, MalformedEvents: 1);
            Assert.Equal(expected, store.ReadLocalUsageLast24Hours(reference));
            Assert.Equal(expected, store.ReadLocalUsageLast24Hours(reference.ToUniversalTime()));
            Assert.Equal(expected, store.ReadLocalUsageLast24Hours(end));
            using var query = db.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM events WHERE thread_id=$thread AND event_type='turn.completed';";
            query.Parameters.AddWithValue("$thread", thread.ThreadId);
            Assert.Equal(8L, query.ExecuteScalar());

            void Insert(DateTimeOffset at, string body, string kind = "turn.completed")
            {
                using var command = db.CreateCommand();
                command.CommandText = "INSERT INTO events(thread_id,event_type,occurred_at,payload_json) VALUES ($thread,$kind,$at,$body);";
                command.Parameters.AddWithValue("$thread", thread.ThreadId);
                command.Parameters.AddWithValue("$kind", kind);
                command.Parameters.AddWithValue("$at", at.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$body", body);
                Assert.Equal(1, command.ExecuteNonQuery());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CannotConstructACompleteDayBeforeTheRepresentableUtcRange()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-local-usage-24h-minimum-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "usage.db"));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.ReadLocalUsageLast24Hours(DateTimeOffset.MinValue));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.ReadLocalUsageLast24Hours(DateTimeOffset.MinValue.AddDays(1).AddTicks(-1)));
            Assert.Equal(new LocalUsageSummary(0, 0, 0), store.ReadLocalUsageLast24Hours(DateTimeOffset.MinValue.AddDays(1)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }
}
