using System.Globalization;
using LiberCode.Core.Automation;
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

    private static ScheduledTaskRecord Fixed(string time) => new("task", "Daily", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: time);

    private static DateTimeOffset Instant(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private sealed class TestClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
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
