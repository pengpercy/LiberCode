using System.Globalization;
using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MessageTimestampFormatterTests
{
    private static CultureInfo EnUs => CultureInfo.GetCultureInfo("en-US");
    private static DateTimeOffset Instant(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    [Fact] // T3 messageTimestamp.test.ts:11–22.
    public void ShowsTimeTodayAndAddsDateOrYearForOlderMessages()
    {
        var format = new MessageTimestampFormatter(() => Instant("2026-11-08T20:00:00Z"),
            () => TimeZoneInfo.Utc, () => EnUs, () => null);
        Assert.Equal("12:05 AM", format.Format("2026-11-08T00:05:00Z"));
        Assert.Equal("11/7 11:55 PM", format.Format("2026-11-07T23:55:00Z"));
        Assert.Equal("11/5/2025 7:17 PM", format.Format("2025-11-05T19:17:00Z"));
    }

    [Fact] // T3 messageTimestamp.test.ts:24–52; inject a viewer zone switch without changing TZ or OS settings.
    public void BothDefaultAndForcedHourCycleFollowViewerZoneChanges()
    {
        var instant = Instant("2026-11-07T04:45:43.877Z");
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var format = new MessageTimestampFormatter(() => instant, () => zone, () => EnUs, () => null);
        var forced = new MessageTimestampFormatter(() => instant, () => zone, () => EnUs, () => true);
        Assert.Equal("11:45 PM", format.Format(instant.ToString("O")));
        Assert.Equal("23:45", forced.Format(instant.ToString("O")));
        zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Bangkok");
        Assert.Equal("11:45 AM", format.Format(instant.ToString("O")));
        Assert.Equal("11:45", forced.Format(instant.ToString("O")));
        Assert.Equal("11/5 3:00 AM", format.Format("2026-11-04T20:00:00Z"));
    }

    [Fact] // T3 messageTimestamp.test.ts:58–64.
    public void ExplicitClockPreferenceOverridesTheDisplayLocale()
    {
        var now = Instant("2026-01-01T20:00:00Z");
        var format24 = new MessageTimestampFormatter(() => now, () => TimeZoneInfo.Utc, () => EnUs, () => true);
        var format12 = new MessageTimestampFormatter(() => now, () => TimeZoneInfo.Utc,
            () => CultureInfo.GetCultureInfo("en-GB"), () => false);
        Assert.Equal("15:07", format24.Format("2026-01-01T15:07:00Z"));
        Assert.Equal("00:07", format24.Format("2026-01-01T00:07:00Z"));
        Assert.Equal("3:07 pm", format12.Format("2026-01-01T15:07:00Z").ToLowerInvariant());
    }

    [Fact] // T3 messageTimestamp.test.ts:66–70.
    public void ExplicitGermanLanguageControlsTheOlderDateEvenWithA24HourClock()
    {
        var format = new MessageTimestampFormatter(() => Instant("2026-11-08T20:00:00Z"), () => TimeZoneInfo.Utc,
            () => CultureInfo.GetCultureInfo("de"), () => true);
        Assert.Equal("5.3. 15:07", format.Format("2026-03-05T15:07:00Z"));
    }

    [Fact]
    public void PreservesLegacyTimeOnlyRowsAndRejectsMalformedInput()
    {
        var format = new MessageTimestampFormatter(() => Instant("2026-11-08T20:00:00Z"),
            () => TimeZoneInfo.Utc, () => EnUs, () => null);
        Assert.Equal("11:05 PM", format.Format("23:05"));
        Assert.Equal("11/7 11:55 PM", format.Format("11-07 23:55"));
        Assert.Equal("", format.Format("invalid"));
    }
}
