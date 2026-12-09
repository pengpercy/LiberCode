using System.Globalization;
using System.Reflection;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3UsageResetCalendarDay()
    {
        // The formatter is the one called by the history warning and composer notice.
        // Supply the viewer zone directly rather than changing process or system TZ.
        var format = typeof(ChatTurnViewModel).GetMethod("FormatUsageLimitReset",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var now = Instant("2026-07-01T23:00:00.000Z");

        Require(Label("2026-07-02T00:30:00.000Z", now) == "8:30 PM (America/New_York)",
            "UTC midnight is still today on the viewer calendar");
        var tomorrow = Label("2026-07-02T05:30:00.000Z", now);
        Require(tomorrow is "tomorrow at 1:30 AM (America/New_York)" or "明天 1:30 AM (America/New_York)",
            "the next viewer day is tomorrow even when fewer than 24 hours away");
        var yesterday = Label("2026-07-01T03:30:00.000Z", now);
        Require(yesterday is "yesterday at 11:30 PM (America/New_York)" or "昨天 11:30 PM (America/New_York)",
            "an earlier UTC hour can belong to the viewer's preceding local date");

        var springTomorrow = Label("2026-03-09T04:30:00.000Z", Instant("2026-03-08T05:30:00.000Z"));
        Require(springTomorrow is "tomorrow at 12:30 AM (America/New_York)" or "明天 12:30 AM (America/New_York)",
            "a 23-hour DST boundary still advances one local calendar date");

        string Label(string reset, DateTimeOffset reference) =>
            (string)format.Invoke(null, [Instant(reset), reference, zone])!;
        static DateTimeOffset Instant(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);
    }
}
