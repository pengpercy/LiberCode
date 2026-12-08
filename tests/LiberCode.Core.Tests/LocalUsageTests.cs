using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalUsageTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-usage-");
    private readonly ModelSelection _model = new("provider", ProviderDriverKind.Codex, "fixture", "");
    private string Database => Path.Combine(_directory.FullName, "usage.db");

    [Fact]
    public void DistinguishesStartedRunsFromMeasuredRunsAndDoesNotRecountForks()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("p", "Project", "Conversation", _model);
        Assert.Equal(new(0, 0, 0), engine.ReadLocalUsage());
        var measured = engine.AppendTurn(thread.ThreadId, "input", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 1250, [], "reply"));
        engine.AppendTurn(thread.ThreadId, "cancelled", "", _model,
            execution: new(_model, null, null, Started: true, Status: ThreadStatus.Interrupted));
        engine.AppendTurn(thread.ThreadId, "not started", "", _model,
            execution: new(_model, null, null, Started: false), workLog: new("", 9000, [], ""));
        engine.AppendTurn(thread.ThreadId, "legacy", "", _model);
        engine.AppendTurn(thread.ThreadId, "invalid duration", "", _model,
            execution: new(_model, null, null), workLog: new("", -1, [], ""));
        engine.ForkThread(thread.ThreadId, "Fork", measured.TurnId);
        using var reopened = new SqliteOrchestrationEngine(Database);

        Assert.Equal(new(3, 1, 1250), reopened.ReadLocalUsage());
    }

    [Fact]
    public void ZeroAndMillisecondMeasurementsRemainDistinctFromMissingDuration()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("p", "Project", "Conversation", _model);
        Assert.Equal(new(0, 0, 0), engine.ReadLocalUsage());

        engine.AppendTurn(thread.ThreadId, "missing", "reply", _model, execution: new(_model, null, null));
        Assert.Equal(new(1, 0, 0), engine.ReadLocalUsage());
        engine.AppendTurn(thread.ThreadId, "zero", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 0, [], "reply"));
        Assert.Equal(new(2, 1, 0), engine.ReadLocalUsage());
        engine.AppendTurn(thread.ThreadId, "one millisecond", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 1, [], "reply"));
        Assert.Equal(new(3, 2, 1), engine.ReadLocalUsage());
    }

    [Fact]
    public void LegacyJsonWithoutTimingFieldsStaysUnknownWhileExplicitZeroRemainsMeasuredAfterReopen()
    {
        string id;
        var confirmed = DateTimeOffset.UnixEpoch.AddMinutes(1);
        using (var store = new SqliteOrchestrationEngine(Database))
        {
            id = store.CreateThread("fixture", "Fixture", "Legacy timing", _model).ThreadId;
            var legacy = store.AppendTurn(id, "legacy", "reply", _model, execution: new(_model, null, null));
            store.AppendTurn(id, "measured zero", "reply", _model,
                execution: new(_model, null, null, ProviderCompletedAt: confirmed, LocalSettlementStartedAt: confirmed),
                workLog: new("", 0, [], "reply"));

            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
            raw.Open();
            using var rewrite = raw.CreateCommand();
            rewrite.CommandText = """
                UPDATE threads SET payload_json = json_set(json_remove(payload_json,
                    '$.turns[0].workLog', '$.turns[0].execution.providerCompletedAt', '$.turns[0].execution.localSettlementStartedAt'),
                    '$.turns[0].workedDurationLabel', '0 s') WHERE thread_id = $thread;
                UPDATE events SET payload_json = json_set(json_remove(payload_json,
                    '$.workLog', '$.execution.providerCompletedAt', '$.execution.localSettlementStartedAt'),
                    '$.workedDurationLabel', '0 s')
                    WHERE thread_id = $thread AND event_type = 'turn.completed' AND json_extract(payload_json, '$.turnId') = $turn;
                """;
            rewrite.Parameters.AddWithValue("$thread", id);
            rewrite.Parameters.AddWithValue("$turn", legacy.TurnId);
            Assert.Equal(2, rewrite.ExecuteNonQuery());
        }

        using var reopened = new SqliteOrchestrationEngine(Database);
        var turns = reopened.GetThread(id)!.Turns;
        Assert.Equal(2, turns.Count);
        Assert.Equal("0 s", turns[0].WorkedDurationLabel);
        Assert.Null(turns[0].WorkLog);
        Assert.Null(turns[0].Execution!.ProviderCompletedAt);
        Assert.Null(turns[0].Execution!.LocalSettlementStartedAt);
        Assert.Equal(0L, turns[1].WorkLog!.DurationMilliseconds);
        Assert.Equal(confirmed, turns[1].Execution!.ProviderCompletedAt);
        Assert.Equal(confirmed, turns[1].Execution!.LocalSettlementStartedAt);
        Assert.Equal(new LocalUsageSummary(2, 1, 0), reopened.ReadLocalUsage());
    }

    [Fact]
    public void OnlyAggregatesFromTheLastSevenDaysAndRemovingAThreadRemovesItsActivity()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var old = engine.CreateThread("p", "Project", "Old", _model);
        var recent = engine.CreateThread("p", "Project", "Recent", _model);
        engine.AppendTurn(old.ThreadId, "past input", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 8000, [], "reply"));
        engine.AppendTurn(recent.ThreadId, "recent input", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 2000, [], "reply"));
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE events SET occurred_at = $past WHERE thread_id = $id;";
            cmd.Parameters.AddWithValue("$past", DateTimeOffset.UtcNow.AddDays(-8).ToString("O"));
            cmd.Parameters.AddWithValue("$id", old.ThreadId);
            cmd.ExecuteNonQuery();
        }

        Assert.Equal(new(1, 1, 2000), engine.ReadLocalUsage());
        engine.DeleteThread(recent.ThreadId);
        Assert.Equal(new(0, 0, 0), engine.ReadLocalUsage());
    }

    [Fact]
    public void KeepsKnownLocalActivityWhenARecentEventIsMalformed()
    {
        using var engine = new SqliteOrchestrationEngine(Database);
        var thread = engine.CreateThread("fixture", "Fixture", "Known activity", _model);
        engine.AppendTurn(thread.ThreadId, "input", "reply", _model,
            execution: new(_model, null, null), workLog: new("", 1250, [], "reply"));

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO events(thread_id, event_type, occurred_at, payload_json) VALUES
                ($thread, 'turn.completed', $now, '{'),
                ($thread, 'turn.completed', $now, '{"execution":{"started":true},"workLog":{"durationMilliseconds":"unknown"}}'),
                ($thread, 'turn.completed', $past, '{');
            """;
        var now = DateTimeOffset.UtcNow;
        command.Parameters.AddWithValue("$thread", thread.ThreadId);
        command.Parameters.AddWithValue("$now", now.AddMinutes(-1).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$past", now.AddDays(-8).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(3, command.ExecuteNonQuery());

        Assert.Equal(new LocalUsageSummary(2, 1, 1250, MalformedEvents: 1), engine.ReadLocalUsage());
        // Reading the summary must not silently erase or rewrite the original rows.
        command.CommandText = "SELECT COUNT(*) FROM events WHERE payload_json = '{';";
        Assert.Equal(2L, command.ExecuteScalar());
    }

    [Fact]
    public void KeepsVerifiedLocalMeasurementsAcrossRestartAndRejectsNumericStartOrOutOfRangeTiming()
    {
        using (var engine = new SqliteOrchestrationEngine(Database))
        {
            var thread = engine.CreateThread("fixture", "Fixture", "Usage shapes", _model);
            engine.AppendTurn(thread.ThreadId, "input", "reply", _model,
                execution: new(_model, null, null), workLog: new("", 1250, [], "reply"));

            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO events(thread_id, event_type, occurred_at, payload_json) VALUES
                    ($thread, 'turn.completed', $now, '{"execution":{"started":1},"workLog":{"durationMilliseconds":33}}'),
                    ($thread, 'turn.completed', $now, '{"execution":{"started":true},"workLog":{"durationMilliseconds":9223372036854775808}}'),
                    ($thread, 'turn.completed', $now, '{"execution":{"started":true},"workLog":{"durationMilliseconds":13.5}}'),
                    ($thread, 'turn.completed', $future, '{"execution":{"started":true},"workLog":{"durationMilliseconds":10}}');
                """;
            var now = DateTimeOffset.UtcNow;
            command.Parameters.AddWithValue("$thread", thread.ThreadId);
            command.Parameters.AddWithValue("$now", now.AddMinutes(-1).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$future", now.AddMinutes(5).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(4, command.ExecuteNonQuery());
        }

        using var reopened = new SqliteOrchestrationEngine(Database);
        var summary = new LocalUsageSummary(3, 1, 1250);
        Assert.Equal(summary, reopened.ReadLocalUsage());
        Assert.Equal(summary, reopened.ReadLocalUsage());
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
