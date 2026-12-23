using System.Globalization;
using LiberCode.Core.Automation;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class ScheduledTaskStructuralEqualityTests(ITestOutputHelper output)
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static DateTimeOffset Instant(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private static ScheduledTaskRecord Interval(long milliseconds) =>
        new("schedule", "Local test schedule", "", ScheduleTriggerKind.Interval, true, IntervalMs: milliseconds);

    private static ScheduledTaskRecord Fixed(string time, int? mask = null) =>
        new("schedule", "Local test schedule", "", ScheduleTriggerKind.FixedTime, true,
            TimeOfDay: time, WeekdayMask: mask);

    private static int WeekdayMask(params int[] days) =>
        days.Aggregate(0, (mask, day) => mask | (1 << day));

    private static DateTimeOffset? Edit(ScheduledTaskRecord before, ScheduledTaskRecord after,
        DateTimeOffset initialTime, DateTimeOffset editTime, DateTimeOffset initialDue)
    {
        var clock = new ManualClock(initialTime);
        var service = new ScheduledTaskService(clock, TimeZoneInfo.Utc);
        service.Upsert(before);
        Assert.Equal(initialDue, service.GetNextDueAt(before.TaskId));
        clock.Now = editTime;
        service.Upsert(after);
        var stored = Assert.Single(service.List());
        Assert.Equal(after with { RunAt = after.RunAt?.ToUniversalTime() }, stored);
        Assert.Null(stored.LastRunAt);
        return service.GetNextDueAt(after.TaskId);
    }

    [Fact]
    public void StructuralScheduleEditsRetainEquivalentPendingSlotsAndResetDistinctSlots()
    {
        // Exact frozen T3 comparisons, interpreted through native schedule representation.
        // Fixed weekdays are sets encoded as a bitmask; omitted and empty sets
        // both mean the default daily schedule (null); raw zero is not used.
        var onceDue = Instant("2026-11-01T08:00:00.000Z");
        var once = new ScheduledTaskRecord("schedule", "Local test schedule", "",
            ScheduleTriggerKind.Once, true, RunAt: Instant("2026-11-01T03:00:00-05:00"));
        Assert.Equal(onceDue, Edit(once, once with { RunAt = onceDue },
            onceDue.AddMinutes(-1), onceDue.AddMinutes(1), onceDue));

        var monday = Instant("2026-07-06T09:00:00Z");
        var beforeMonday = monday.AddMinutes(-1);
        var afterMonday = monday.AddMinutes(1);
        Assert.Equal(monday, Edit(Fixed("09:00", WeekdayMask(1, 2)),
            Fixed("09:00", WeekdayMask(1, 2)), beforeMonday, afterMonday, monday));
        Assert.Equal(monday, Edit(Fixed("09:00", WeekdayMask(5, 1)),
            Fixed("09:00", WeekdayMask(1, 5, 5)), beforeMonday, afterMonday, monday));
        Assert.Equal(monday, Edit(Fixed("09:00"), Fixed("09:00", WeekdayMask(0, 1, 2, 3, 4, 5, 6)),
            beforeMonday, afterMonday, monday));
        Assert.Equal(monday, Edit(Fixed("09:00", null), Fixed("09:00"), beforeMonday, afterMonday, monday));
        Assert.Equal(monday.AddDays(2), Edit(Fixed("09:00", WeekdayMask(1, 2)),
            Fixed("09:00", WeekdayMask(1, 3)), beforeMonday, afterMonday, monday));
        Assert.Equal(monday.AddMinutes(30), Edit(Fixed("09:00"), Fixed("09:30"),
            beforeMonday, afterMonday, monday));

        var start = monday.AddHours(-1);
        var editAt = start.AddSeconds(20);
        var originalDue = start.AddSeconds(60);
        Assert.Equal(originalDue, Edit(Interval(60_000), Interval(60_000), start, editAt, originalDue));
        Assert.Equal(editAt.AddSeconds(120), Edit(Interval(60_000), Interval(120_000), start, editAt, originalDue));
        Assert.Equal(monday, Edit(Interval(60_000), Fixed("09:00"), start, editAt, originalDue));

        output.WriteLine("native schedule equality preflight: UTC once, fixed weekday set and default daily normalization, unchanged interval and distinct interval/time/weekdays/kind all preserve or reset the pending slot as expected");
        var actual = Edit(Interval(60_000), Interval(30_000), start, editAt, originalDue);
        if (actual == editAt.AddSeconds(60))
            output.WriteLine("native schedule equality old outcome: equivalent 60s-to-30s edit incorrectly reset the pending slot from T0+60s to T0+80s");

        Assert.True(actual == originalDue,
            "native schedule equality red: effective 60s interval must retain the original due slot after a 30s edit");
        output.WriteLine("native schedule equality accepted: all eleven exact frozen structural comparisons preserve or reset real native scheduled slots; no task dispatched");
    }
}
