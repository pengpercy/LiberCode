using System.Diagnostics;
using System.Globalization;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

// First apps/server slice at T3 15a3ce8d56336fe98a388f7582830cbb60511b99.
// Run production LiberCode operations over disposable SQLite, not copies of upstream algorithms.
public sealed class T3ServerScheduledParityTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("libercode-t3-server-schedule-").FullName;
    private string Database => Path.Combine(_temp, "fixture.schedules.db");

    [Fact(DisplayName = "T3 ScheduledTaskService: loads only due tasks and skips corrupt due rows without decoding settled tasks")]
    public void LoadsOnlyDueRowsAndDoesNotExposeCorruptPromptsOrCredentials()
    {
        var now = Instant("2026-09-09T12:00:00.000Z");
        const string promptSecret = "PROMPT-SECRET-DO-NOT-LOG";
        const string credential = "123-CREDENTIAL-SECRET-DO-NOT-LOG";
        // Simulate the upstream permissive/legacy shape for a null task identifier.
        // The modern SQLite schema already rejects null identifiers at write time.
        using (var db = Connect())
            Exec(db, """
                CREATE TABLE local_scheduled_tasks (
                    task_id TEXT PRIMARY KEY, title TEXT NOT NULL, prompt TEXT NOT NULL,
                    trigger_kind INTEGER NOT NULL, enabled INTEGER NOT NULL, interval_ms INTEGER, time_of_day TEXT,
                    run_at TEXT, last_run_at TEXT, next_at TEXT, processed_due_at TEXT, zone_id TEXT NOT NULL);
                """);
        var service = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, new FrozenClock(now));
        using (var db = Connect())
        {
            Insert(db, "due-now", At(now));
            Insert(db, "", At(now));
            Insert(db, "   ", At(now));
            Insert(db, null, At(now));
            Insert(db, "due-earlier", At(now.AddHours(-1)), status: "failed");
            Insert(db, "due-bad-date", "");
            Insert(db, "due-corrupt", At(now), interval: "broken");
            Insert(db, "due-cred", At(now), interval: credential);
            Insert(db, "disabled", At(now), enabled: false, interval: "broken");
            Insert(db, "future", At(now.AddMilliseconds(1)), interval: "broken");
            Insert(db, "unscheduled", null, interval: "broken");
            Insert(db, "running", At(now), status: "running", interval: "broken");
        }

        using var warnings = new StringWriter(CultureInfo.InvariantCulture);
        using var listener = new TextWriterTraceListener(warnings);
        Trace.Listeners.Add(listener);
        try
        {
            var due = service.PreviewDueForClaim();
            listener.Flush();
            Assert.Equal(new[] { "due-earlier", "due-now" }, due.Select(item => item.TaskId).ToArray());
            Assert.Contains("Skipped 6 unreadable due schedule records", warnings.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(promptSecret, warnings.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(credential, warnings.ToString(), StringComparison.Ordinal);
        }
        finally { Trace.Listeners.Remove(listener); }

        using var reopened = Connect();
        Assert.Equal(12L, Scalar(reopened, "SELECT count(*) FROM local_scheduled_tasks"));
        Assert.Equal("running", Scalar(reopened, "SELECT last_run_status FROM local_scheduled_tasks WHERE task_id='running'"));
        Assert.Equal(credential, Scalar(reopened, "SELECT interval_ms FROM local_scheduled_tasks WHERE task_id='due-cred'"));
        Assert.Equal(promptSecret, Scalar(reopened, "SELECT prompt FROM local_scheduled_tasks WHERE task_id='due-earlier'"));

        static void Insert(SqliteConnection db, string? id, string? next, bool enabled = true, string status = "never", object? interval = null)
        {
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO local_scheduled_tasks
                    (task_id,title,prompt,trigger_kind,enabled,interval_ms,next_at,zone_id,definition_revision,last_run_status)
                VALUES ($id,'fixture',$prompt,0,$enabled,$interval,$next,'UTC',$revision,$status);
                """;
            command.Parameters.AddWithValue("$id", (object?)id ?? DBNull.Value);
            command.Parameters.AddWithValue("$prompt", promptSecret);
            command.Parameters.AddWithValue("$enabled", enabled);
            command.Parameters.AddWithValue("$interval", interval ?? 60_000L);
            command.Parameters.AddWithValue("$next", (object?)next ?? DBNull.Value);
            command.Parameters.AddWithValue("$revision", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("$status", status);
            command.ExecuteNonQuery();
        }
    }

    [Theory(DisplayName = "T3 ScheduledTaskService.interval: persists elapsed interval across local DST boundaries")]
    [InlineData("2026-03-08T06:30:00.000Z", "2026-03-08T08:30:00.000Z")]
    [InlineData("2026-11-01T05:30:00.000Z", "2026-11-01T07:30:00.000Z")]
    public void PersistsElapsedInterval(string from, string expected)
    {
        var clock = new FrozenClock(Instant(from));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, zone, clock);
        var service = Open();
        var task = service.Upsert(Definition("interval", ScheduleTriggerKind.Interval) with { IntervalMs = 7_200_000 });
        Assert.Equal(Instant(expected), service.GetNextDueAt(task.TaskId));
        Assert.Equal(Instant(expected), Assert.Single(Open().ListOverview()).NextAt);

        Assert.False(service.SetEnabled(task.TaskId, false)!.Enabled);
        Assert.Null(service.GetNextDueAt(task.TaskId));
        Assert.True(service.SetEnabled(task.TaskId, true)!.Enabled);
        Assert.Equal(Instant(expected), service.GetNextDueAt(task.TaskId));

        // A synthetic run failure, without spinning up orchestration/provider processes.
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(task.TaskId)!, "fixture-thread", clock.Now, manualRequestedAt: clock.Now));
        Assert.True(service.FinishLocalRun(task.TaskId, "fixture-thread", clock.Now, "failed"));
        var persisted = Assert.Single(Open().ListOverview());
        Assert.Equal("failed", persisted.Task.LastRunStatus);
        Assert.Equal(clock.Now, persisted.Task.LastRunAt);
        Assert.Equal(Instant(expected), persisted.NextAt);
    }

    [Theory(DisplayName = "T3 ScheduledTaskService.interval: keeps fixed-time schedules on the local calendar")]
    [InlineData("2026-03-07T23:30:00.000Z", "2026-03-08T13:00:00.000Z")]
    [InlineData("2026-10-31T23:30:00.000Z", "2026-11-01T14:00:00.000Z")]
    public void PersistsFixedTimeAcrossLocalDstTransitions(string from, string expected)
    {
        var clock = new FrozenClock(Instant(from));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var service = ScheduledTaskService.OpenLocal(Database, zone, clock);
        var task = service.Upsert(Definition("fixed", ScheduleTriggerKind.FixedTime) with { TimeOfDay = "09:00" });
        Assert.Equal(Instant(expected), service.GetNextDueAt(task.TaskId));
        var reopened = ScheduledTaskService.OpenLocal(Database, zone, clock);
        Assert.Equal(Instant(expected), Assert.Single(reopened.ListOverview()).NextAt);
        Assert.Equal(9, reopened.ToLocalTime(Instant(expected)).Hour);
    }

    [Fact(DisplayName = "T3 ScheduledTaskService.interval: runs a one-time schedule once and rejects past times")]
    public void EarlyManualRunLeavesSlotButManualRunWithinDueConsumesItAtomically()
    {
        var clock = new FrozenClock(Instant("2026-11-01T07:59:00.000Z"));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, zone, clock);
        var service = Open();
        var task = service.Upsert(Definition("once", ScheduleTriggerKind.Once) with { RunAt = Instant("2026-11-01T03:00:00-05:00") });
        var due = Instant("2026-11-01T08:00:00.000Z");
        Assert.Equal(TimeSpan.Zero, task.RunAt!.Value.Offset);
        Assert.Equal(due, service.GetNextDueAt(task.TaskId));

        var early = clock.Now;
        // Slow workspace preparation crossed the slot, but the manual request was made before it.
        clock.Now = clock.Now.AddMinutes(2);
        var actualStart = clock.Now;
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(task.TaskId)!, "early", actualStart, manualRequestedAt: early));
        Assert.Empty(Open().PreviewDueForClaim());
        Assert.True(service.FinishLocalRun(task.TaskId, "early", actualStart, "failed"));
        Assert.Equal(due, Assert.Single(Open().PreviewDueForClaim()).DueAt);

        var current = clock.Now;
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(task.TaskId)!, "due", current, manualRequestedAt: current));
        Assert.Null(Open().GetNextDueAt(task.TaskId));
        Assert.False(Open().TryStartLocalRun(service.CaptureLocalDefinitionEdit(task.TaskId)!, "overlap", current, manualRequestedAt: current));
        Assert.True(service.FinishLocalRun(task.TaskId, "due", current, "failed"));
        Assert.Empty(Open().PreviewDueForClaim());
        Assert.Null(Open().TryClaimDue(task.TaskId));
        service.SetEnabled(task.TaskId, false);
        var disabled = service.CaptureLocalDefinitionEdit(task.TaskId)!;
        Assert.Equal(ScheduledDefinitionEditStatus.Invalid,
            service.TryApplyLocalDefinitionEdit(disabled, disabled.Definition with { Enabled = true }));
        Assert.Throws<ArgumentException>(() => service.Upsert(task with { TaskId = "late" }));
    }

    [Fact(DisplayName = "T3 ScheduledTaskService: releases interrupted runs on startup and still executes due tasks, skipping corrupt rows")]
    public void ExclusiveStartupRecoveryReleasesRunningMarkersWithoutReplayingClaimedSlots()
    {
        var clock = new FrozenClock(Instant("2026-09-09T11:59:00Z"));
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var service = Open();
        var due = clock.Now.AddMinutes(1);
        var early = service.Upsert(Definition("stuck-valid", ScheduleTriggerKind.Once) with { RunAt = due });
        var consumed = service.Upsert(Definition("claimed-once", ScheduleTriggerKind.Once) with { RunAt = due });
        service.Upsert(Definition("due-healthy", ScheduleTriggerKind.Once) with { RunAt = due });
        service.Upsert(Definition("due-corrupt", ScheduleTriggerKind.Interval) with { IntervalMs = 60_000 });
        service.Upsert(Definition("stuck-corrupt", ScheduleTriggerKind.Interval) with { IntervalMs = 60_000 });
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit("stuck-corrupt")!, "previous", clock.Now));
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(early.TaskId)!, "previous", clock.Now, manualRequestedAt: clock.Now));
        clock.Now = due;
        Assert.NotNull(service.TryClaimDue(consumed.TaskId));
        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(consumed.TaskId)!, "previous", clock.Now));
        using (var db = Connect()) Exec(db, """
            UPDATE local_scheduled_tasks SET interval_ms='CORRUPT' WHERE task_id IN ('due-corrupt','stuck-corrupt');
            """);

        var reopened = Open();
        Assert.Equal("running", reopened.CaptureLocalDefinitionEdit(early.TaskId)!.Definition.LastRunStatus);
        Assert.Equal(new[] { "due-healthy" }, reopened.PreviewDueForClaim().Select(task => task.TaskId));
        Assert.Equal(3, reopened.RecoverInterruptedLocalRuns());
        Assert.Equal(0, reopened.RecoverInterruptedLocalRuns());
        Assert.Equal("interrupted", reopened.CaptureLocalDefinitionEdit(early.TaskId)!.Definition.LastRunStatus);
        Assert.Equal("interrupted", reopened.CaptureLocalDefinitionEdit(consumed.TaskId)!.Definition.LastRunStatus);
        Assert.Null(reopened.TryClaimDue(consumed.TaskId));

        var dueRows = reopened.PreviewDueForClaim();
        Assert.Equal(new[] { "due-healthy", "stuck-valid" }, dueRows.Select(task => task.TaskId));
        foreach (var pending in dueRows)
        {
            var definition = reopened.CaptureLocalDefinitionEdit(pending.TaskId)!;
            Assert.Equal(due, reopened.TryClaimPreviewedDue(pending)!.DueAt);
            Assert.True(reopened.TryStartLocalRun(definition, "fixture", clock.Now));
            Assert.True(reopened.FinishLocalRun(pending.TaskId, "fixture", clock.Now, "failed"));
            Assert.Equal("failed", Open().CaptureLocalDefinitionEdit(pending.TaskId)!.Definition.LastRunStatus);
        }
        Assert.Empty(Open().PreviewDueForClaim());
        using var db2 = Connect();
        Assert.Equal("interrupted", Scalar(db2, "SELECT last_run_status FROM local_scheduled_tasks WHERE task_id='stuck-corrupt'"));
        Assert.Equal("CORRUPT", Scalar(db2, "SELECT interval_ms FROM local_scheduled_tasks WHERE task_id='stuck-corrupt'"));
    }

    [Fact(DisplayName = "T3 ScheduledTaskService.schedule: a fixed-time slot missed while the server was off shows on the task")]
    public void MissedFixedSlotsAreVisibleAndOnlyTheMostRecentEligibleSlotCanClaim()
    {
        var clock = new FrozenClock(Instant("2026-07-01T08:00:00.000Z"));
        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var service = Open();
        var start = clock.Now;
        var task = service.Upsert(Definition("morning", ScheduleTriggerKind.FixedTime) with { TimeOfDay = "09:00" });

        Assert.True(service.TryStartLocalRun(service.CaptureLocalDefinitionEdit(task.TaskId)!, "manual", start, manualRequestedAt: start));
        Assert.True(service.FinishLocalRun(task.TaskId, "manual", start, "completed"));

        clock.Now = Instant("2026-07-01T09:30:06.000Z");
        var reopened = Open();
        Assert.Empty(reopened.PreviewDueForClaim());
        Assert.Equal(0, reopened.AdvanceMissedFixedTimeSlots(_ => false));
        Assert.Equal("completed", Assert.Single(reopened.List()).LastRunStatus);
        Assert.Equal(1, reopened.AdvanceMissedFixedTimeSlots());
        Assert.Equal(0, reopened.AdvanceMissedFixedTimeSlots());
        var afterMiss = Assert.Single(Open().ListOverview());
        Assert.Equal(Instant("2026-07-02T09:00:00.000Z"), afterMiss.NextAt);
        Assert.Equal("missed", afterMiss.Task.LastRunStatus);
        Assert.Equal(start, afterMiss.Task.LastRunAt); // no fabricated dispatch time
        Assert.Empty(Open().PreviewDueForClaim());

        clock.Now = Instant("2026-07-03T09:05:06.000Z");
        Assert.Equal(1, Open().AdvanceMissedFixedTimeSlots());
        var current = Assert.Single(Open().PreviewDueForClaim());
        Assert.Equal(Instant("2026-07-03T09:00:00.000Z"), current.DueAt);
        var latest = Open();
        Assert.NotNull(latest.TryClaimPreviewedDue(current));
        Assert.Null(reopened.TryClaimPreviewedDue(current));
        Assert.Equal(Instant("2026-07-04T09:00:00.000Z"), latest.GetNextDueAt(task.TaskId));
        Assert.True(latest.TryStartLocalRun(latest.CaptureLocalDefinitionEdit(task.TaskId)!, "interrupted", clock.Now));

        clock.Now = Instant("2026-07-05T09:05:06.000Z");
        Assert.Equal(1, Open().RecoverInterruptedLocalRuns());
        Assert.Equal(1, Open().AdvanceMissedFixedTimeSlots());
        var recovered = Assert.Single(Open().PreviewDueForClaim());
        Assert.Equal(Instant("2026-07-05T09:00:00.000Z"), recovered.DueAt);
        Assert.NotNull(Open().TryClaimPreviewedDue(recovered));
        Assert.Equal(Instant("2026-07-06T09:00:00.000Z"), Open().GetNextDueAt(task.TaskId));
    }

    private static ScheduledTaskRecord Definition(string id, ScheduleTriggerKind schedule) =>
        new(id, "Fixture", "Only local assertion", schedule, Enabled: true);
    private static DateTimeOffset Instant(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
    private static string At(DateTimeOffset instant) => instant.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
    private static void Exec(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
    private static object? Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private sealed class FrozenClock(DateTimeOffset now) : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
