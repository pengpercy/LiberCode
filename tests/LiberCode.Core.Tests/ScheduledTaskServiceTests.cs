using System.Globalization;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledTaskServiceTests
{
    [Fact]
    public void FixedTimeClaimsEarlierRepeatedHourAndDoesNotRepeatAfterClockRollback()
    {
        var clock = new TestClock(Instant("2026-11-01T04:00:00Z"));
        var service = new ScheduledTaskService(clock, EasternFixture());
        service.Upsert(Fixed("1:30"));
        Assert.Equal(Instant("2026-11-01T05:30:00Z"), service.GetNextDueAt("task"));

        clock.Now = Instant("2026-11-01T05:30:00Z");
        Assert.Equal(new ScheduledOccurrence("task", clock.Now), service.TryClaimDue("task"));
        clock.Now = Instant("2026-11-01T05:29:00Z");
        service.SetEnabled("task", false);
        service.SetEnabled("task", true);
        Assert.Null(service.TryClaimDue("task"));
        clock.Now = Instant("2026-11-01T06:30:00Z");
        Assert.Null(service.TryClaimDue("task"));
        Assert.Equal(Instant("2026-11-02T06:30:00Z"), service.GetNextDueAt("task"));
    }

    [Fact]
    public void FixedTimePreservesMinutesInsideSpringForwardGap()
    {
        var clock = new TestClock(Instant("2026-03-08T05:00:00Z"));
        var service = new ScheduledTaskService(clock, EasternFixture());
        service.Upsert(Fixed("02:30"));
        Assert.Equal(Instant("2026-03-08T07:30:00Z"), service.GetNextDueAt("task"));
        clock.Now = Instant("2026-03-08T07:00:00Z");
        Assert.Null(service.TryClaimDue("task"));
        clock.Now = Instant("2026-03-08T07:30:00Z");
        Assert.Equal(new ScheduledOccurrence("task", clock.Now), service.TryClaimDue("task"));
        Assert.Equal(Instant("2026-03-09T06:30:00Z"), service.GetNextDueAt("task"));
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void FixedTimeUsesInclusiveGraceAndUnchangedEditsPreservePendingSlot(int minutes, bool claimed)
    {
        var clock = new TestClock(Instant("2026-12-05T08:00:00Z"));
        var service = new ScheduledTaskService(clock, TimeZoneInfo.Utc);
        service.Upsert(Fixed("9:00"));
        var due = Instant("2026-12-05T09:00:00Z");
        clock.Now = due.AddMinutes(minutes);
        service.Upsert(Fixed("09:00") with { Title = "Renamed while pending" });

        Assert.Equal(due, service.GetNextDueAt("task"));
        Assert.Equal(claimed ? new ScheduledOccurrence("task", due) : null, service.TryClaimDue("task"));
        Assert.Equal(due.AddDays(1), service.GetNextDueAt("task"));
        Assert.Null(service.TryClaimDue("task"));
    }

    [Fact]
    public async Task RegisteredOneOffClaimsLateExactlyOnceEvenWithConcurrentPollers()
    {
        var clock = new TestClock(Instant("2026-12-05T12:00:00Z"));
        var service = new ScheduledTaskService(clock);
        var due = clock.Now.AddMinutes(10);
        var once = new ScheduledTaskRecord("once", "One off", "", ScheduleTriggerKind.Once, true, RunAt: due);
        service.Upsert(once);
        Assert.Null(service.TryClaimDue("once"));

        clock.Now = due.AddDays(2);
        var contenders = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ =>
            Task.Run(() => service.TryClaimDue("once"))));
        Assert.Equal(new ScheduledOccurrence("once", due), Assert.Single(contenders.OfType<ScheduledOccurrence>()));
        service.Upsert(once with { Title = "Renamed after consumption" });
        Assert.Null(service.GetNextDueAt("once"));
        Assert.Null(service.TryClaimDue("once"));
        Assert.Null(Assert.Single(service.List()).LastRunAt);
        Assert.Throws<ArgumentException>(() => service.Upsert(once with { TaskId = "already-past" }));

        clock.Now = due.AddMinutes(-1);
        service.SetEnabled("once", false);
        service.SetEnabled("once", true);
        clock.Now = due;
        Assert.Null(service.TryClaimDue("once"));
    }

    [Fact]
    public void IntervalAdvancesElapsedTimeAndCoalescesMissedSlots()
    {
        var clock = new TestClock(Instant("2026-11-01T05:30:00Z"));
        var service = new ScheduledTaskService(clock, EasternFixture());
        service.Upsert(new("interval", "Interval", "", ScheduleTriggerKind.Interval, true, IntervalMs: 3_600_000));
        var due = Instant("2026-11-01T06:30:00Z");
        Assert.Equal(due, service.GetNextDueAt("interval"));
        clock.Now = Instant("2026-11-01T10:30:00Z");
        Assert.Equal(new ScheduledOccurrence("interval", due), service.TryClaimDue("interval"));
        Assert.Equal(clock.Now.AddHours(1), service.GetNextDueAt("interval"));
        Assert.Null(service.TryClaimDue("interval"));
        service.SetEnabled("interval", false);
        Assert.Null(service.GetNextDueAt("interval"));
        service.SetEnabled("interval", true);
        Assert.Equal(clock.Now.AddHours(1), service.GetNextDueAt("interval"));
    }

    [Fact]
    public void PreviewUsesOneInstantAndReturnsOnlyEligibleOccurrencesInStableOrder()
    {
        var start = Instant("2026-07-01T08:00:00Z");
        var clock = new TestClock(start);
        var service = new ScheduledTaskService(clock);
        service.Upsert(new("first", "C", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        service.Upsert(new("zeta", "A", "", ScheduleTriggerKind.Once, true, RunAt: start.AddMinutes(10)));
        service.Upsert(new("alpha", "B", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: "08:10"));
        service.Upsert(new("future", "D", "", ScheduleTriggerKind.Once, true, RunAt: start.AddMinutes(30)));
        service.Upsert(new("disabled", "E", "", ScheduleTriggerKind.Once, false, RunAt: start.AddMinutes(2)));
        service.Upsert(new("webhook", "F", "", ScheduleTriggerKind.Webhook, true));

        clock.Now = start.AddMinutes(20);
        var before = clock.ReadCount;
        ScheduledOccurrence[] expected =
        [
            new("first", start.AddMinutes(1)),
            new("alpha", start.AddMinutes(10)),
            new("zeta", start.AddMinutes(10))
        ];

        Assert.Equal(expected, service.PreviewDue().ToArray());
        Assert.Equal(before + 1, clock.ReadCount);
        Assert.Equal(expected, service.PreviewDue().ToArray());
        Assert.All(service.List(), task => Assert.Null(task.LastRunAt));

        clock.Now = clock.Now.AddTicks(1);
        Assert.Equal(new[] { expected[0], expected[2] }, service.PreviewDue().ToArray());
        Assert.Equal(expected[0].DueAt, service.GetNextDueAt("first"));
        Assert.Equal(expected[1].DueAt, service.GetNextDueAt("alpha"));
        Assert.Equal(expected[2], service.TryClaimDue("zeta"));
        Assert.Equal(expected[0], Assert.Single(service.PreviewDue()));
    }

    [Theory]
    [InlineData("2026-03-08T05:00:00Z", "02:30", "2026-03-08T07:30:00Z", "2026-03-08T07:45:00Z", "2026-03-09T06:30:00Z")]
    [InlineData("2026-11-01T04:00:00Z", "01:30", "2026-11-01T05:30:00Z", "2026-11-01T06:30:00Z", "2026-11-02T06:30:00Z")]
    public void PreviewHonorsDaylightTransitionsAndHidesADueTaskWhileDisabled(
        string before, string time, string expectedDue, string resume, string expectedNext)
    {
        var clock = new TestClock(Instant(before));
        var service = new ScheduledTaskService(clock, EasternFixture());
        service.Upsert(Fixed(time));
        var due = Instant(expectedDue);
        Assert.Equal(due, service.GetNextDueAt("task"));
        clock.Now = due.AddTicks(-1);
        Assert.Empty(service.PreviewDue());

        clock.Now = due;
        Assert.Equal(new ScheduledOccurrence("task", due), Assert.Single(service.PreviewDue()));
        Assert.Equal(due, service.GetNextDueAt("task"));
        Assert.False(service.SetEnabled("task", false)!.Enabled);
        Assert.Empty(service.PreviewDue());

        clock.Now = Instant(resume);
        Assert.Empty(service.PreviewDue());
        Assert.True(service.SetEnabled("task", true)!.Enabled);
        Assert.Empty(service.PreviewDue());
        var next = Instant(expectedNext);
        Assert.Equal(next, service.GetNextDueAt("task"));

        clock.Now = next;
        Assert.Equal(new ScheduledOccurrence("task", next), Assert.Single(service.PreviewDue()));
        Assert.Equal(next, service.GetNextDueAt("task"));
        Assert.Null(Assert.Single(service.List()).LastRunAt);
    }

    [Fact]
    public async Task CompetingSqlitePreviewsAfterReopenDoNotAdvanceAnyPersistedScheduleState()
    {
        var root = Directory.CreateTempSubdirectory("libercode-preview-only-");
        try
        {
            var database = Path.Combine(root.FullName, "schedule.db");
            var before = Instant("2026-11-01T04:00:00Z");
            var due = Instant("2026-11-01T05:30:00Z");
            var clock = new TestClock(before);
            var zone = EasternFixture();
            var first = ScheduledTaskService.OpenLocal(database, zone, clock);
            first.Upsert(Fixed("01:30") with { TaskId = "zeta" });
            first.Upsert(Fixed("01:30") with { TaskId = "alpha" });
            first.Upsert(Fixed("01:30") with { TaskId = "paused" });
            var peerClock = new TestClock(before);
            var peer = ScheduledTaskService.OpenLocal(database, zone, peerClock);
            Assert.False(peer.SetEnabled("paused", false)!.Enabled);

            var originalRows = ReadPreviewRows(database);
            Assert.Equal(3, originalRows.Count);
            Assert.All(originalRows, row =>
            {
                Assert.Null(row.Processed);
                Assert.Null(row.LastRun);
            });
            Assert.Null(Assert.Single(originalRows, row => row.Id == "paused").Next);

            var freshClock = new TestClock(due);
            var reopened = ScheduledTaskService.OpenLocal(database, zone, freshClock);
            clock.Now = peerClock.Now = due;
            ScheduledOccurrence[] expected = [new("alpha", due), new("zeta", due)];
            var previews = await Task.WhenAll(new[] { first, peer, reopened }.Select(store => Task.Run(() => store.PreviewDue())));
            Assert.All(previews, observed => Assert.Equal(expected, observed.ToArray()));
            Assert.Equal(originalRows.ToArray(), ReadPreviewRows(database).ToArray());

            // The second local 01:30 is outside the first occurrence's grace
            // period. Merely looking must not consume or advance the stale slot.
            freshClock.Now = Instant("2026-11-01T06:30:00Z");
            Assert.Empty(reopened.PreviewDue());
            Assert.Equal(originalRows.ToArray(), ReadPreviewRows(database).ToArray());
            var again = ScheduledTaskService.OpenLocal(database, zone, new TestClock(due));
            Assert.Equal(expected, again.PreviewDue().ToArray());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static IReadOnlyList<(string Id, long Enabled, string? Next, string? Processed, string? LastRun)> ReadPreviewRows(string database)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT task_id, enabled, next_at, processed_due_at, last_run_at
            FROM local_scheduled_tasks ORDER BY task_id;
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<(string, long, string?, string?, string?)>();
        while (reader.Read())
            rows.Add((reader.GetString(0), reader.GetInt64(1), ReadOptional(2), ReadOptional(3), ReadOptional(4)));
        return rows;

        string? ReadOptional(int index) => reader.IsDBNull(index) ? null : reader.GetString(index);
    }

    private static ScheduledTaskRecord Fixed(string time) => new("task", "Daily", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: time);

    private static DateTimeOffset Instant(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public int ReadCount { get; private set; }
        public override DateTimeOffset GetUtcNow()
        {
            ReadCount++;
            return Now;
        }
    }

    private static TimeZoneInfo EasternFixture()
    {
        var twoAm = DateTime.MinValue.AddHours(2);
        var spring = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(twoAm, 3, 2, DayOfWeek.Sunday);
        var fall = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(twoAm, 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), TimeSpan.FromHours(1), spring, fall);
        return TimeZoneInfo.CreateCustomTimeZone("east-fixture", TimeSpan.FromHours(-5),
            "East fixture", "Standard fixture", "Daylight fixture", [rule]);
    }
}
