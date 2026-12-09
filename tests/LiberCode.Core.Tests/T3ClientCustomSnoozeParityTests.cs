using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

// T3 pin 15a3ce8d56336fe98a388f7582830cbb60511b99, packages/client-runtime/src/state/customSnooze.test.ts.
public sealed class T3ClientCustomSnoozeParityTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 14, 14, 30, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

    [Fact] // L10
    public void RejectsNonFutureCalendarInput()
    {
        Assert.Null(CustomThreadSnooze.FromLocalCalendar("2026-09-14", "14:30", Now, TimeZoneInfo.Utc));
        Assert.Null(CustomThreadSnooze.FromLocalCalendar("2026-02-30", "18:00", Now.AddYears(-1), TimeZoneInfo.Utc));
    }

    [Fact] // L17
    public void ResolvesFractionalHoursFromConfirmation()
    {
        var confirmedAt = Now.AddMinutes(5);
        Assert.Equal(confirmedAt.AddMinutes(90), CustomThreadSnooze.FromDuration("1.5", ThreadSnoozeUnit.Hours, confirmedAt));
    }

    [Theory] // L27
    [InlineData("0")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e300")]
    public void RejectsInvalidDuration(string amount) =>
        Assert.Null(CustomThreadSnooze.FromDuration(amount, ThreadSnoozeUnit.Hours, Now));

    [Fact] // L31
    public void RejectsNonexistentLocalTimeAcrossDaylightSaving()
    {
        Assert.Null(CustomThreadSnooze.FromLocalCalendar("2027-03-14", "02:30",
            new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero), Pacific));
    }

    [Fact] // L41
    public void TreatsDurationDayAs24HoursAcrossDaylightSaving()
    {
        var before = new DateTimeOffset(2027, 3, 13, 12, 0, 0, TimeSpan.FromHours(-8));
        var expected = new DateTimeOffset(2027, 3, 14, 13, 0, 0, TimeSpan.FromHours(-7));
        Assert.Equal(expected, CustomThreadSnooze.FromDuration("1", ThreadSnoozeUnit.Days, before));
    }

    [Fact] // Native neighbor of the Android Compose picker conversion, not a port of it.
    public void LocalCalendarSeparatelyEnteredDayPreservesMinutesAcrossUtcMidnight()
    {
        var fixtureZone = TimeZoneInfo.CreateCustomTimeZone("Fixture-07", TimeSpan.FromHours(-7),
            "Fixture -07:00", "Fixture -07:00");
        var confirmed = new DateTimeOffset(2026, 9, 16, 23, 45, 0, TimeSpan.FromHours(-7));
        var first = CustomThreadSnooze.FromLocalCalendar("2026-09-20", "23:45", confirmed, fixtureZone);
        var adjacent = CustomThreadSnooze.FromLocalCalendar("2026-09-21", "23:45", confirmed, fixtureZone);

        Assert.Equal(new DateTimeOffset(2026, 9, 21, 6, 45, 0, TimeSpan.Zero), first);
        Assert.Equal(new DateTimeOffset(2026, 9, 22, 6, 45, 0, TimeSpan.Zero), adjacent);
        Assert.Equal(new DateTime(2026, 9, 20, 23, 45, 0), TimeZoneInfo.ConvertTime(first!.Value, fixtureZone).DateTime);
        Assert.Equal(new DateTime(2026, 9, 21, 23, 45, 0), TimeZoneInfo.ConvertTime(adjacent!.Value, fixtureZone).DateTime);
    }

    [Fact] // Additional desktop validation, not a separate upstream case.
    public void ResolvesAmbiguousFallBackToEarlierInstant()
    {
        var before = new DateTimeOffset(2027, 10, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2027, 11, 7, 8, 30, 0, TimeSpan.Zero),
            CustomThreadSnooze.FromLocalCalendar("2027-11-07", "01:30", before, Pacific));
    }
}
