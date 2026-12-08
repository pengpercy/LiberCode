using System.Globalization;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

internal static class ChatMessageTime
{
    private static readonly Lock ZoneGate = new();
    private static long _checkedAt;
    private static TimeZoneInfo? _localZone;
    private static readonly MessageTimestampFormatter Formatter = new(
        () => DateTimeOffset.Now, CurrentZone, () => UiText.UsageNumberCulture,
        () => MessageTimestampFormatter.Uses24Hours(CultureInfo.CurrentCulture));

    internal static string Format(string value) => Formatter.Format(value);

    private static TimeZoneInfo CurrentZone()
    {
        lock (ZoneGate)
        {
            var now = Environment.TickCount64;
            if (_localZone is null || now - _checkedAt >= 1_000)
            {
                // .NET holds the OS zone in process cache; refresh the cache, not
                // the system's configuration, once per second across visible rows.
                TimeZoneInfo.ClearCachedData();
                _localZone = TimeZoneInfo.Local;
                _checkedAt = now;
            }
            return _localZone;
        }
    }
}
