using System.Globalization;

namespace LiberCode.Core.Orchestration;

public enum ThreadSnoozeUnit { Minutes, Hours, Days }

public static class CustomThreadSnooze
{
    public static DateTimeOffset? FromDuration(string? amount, ThreadSnoozeUnit unit, DateTimeOffset confirmedAt)
    {
        var multiplier = unit switch { ThreadSnoozeUnit.Minutes => 60_000d, ThreadSnoozeUnit.Hours => 3_600_000d,
            ThreadSnoozeUnit.Days => 86_400_000d, _ => 0d };
        if (multiplier == 0 || !double.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out var quantity) ||
            !double.IsFinite(quantity) || quantity <= 0) return null;
        var elapsed = Math.Truncate(quantity * multiplier);
        if (!double.IsFinite(elapsed) || elapsed <= 0) return null;
        try { return confirmedAt.ToUniversalTime().AddMilliseconds(elapsed); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public static DateTimeOffset? FromLocalCalendar(string? date, string? time, DateTimeOffset confirmedAt, TimeZoneInfo zone)
    {
        if (date?.Length != 10 || time?.Length != 5 ||
            !DateTime.TryParseExact(date + "T" + time, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local) || zone.IsInvalidTime(local)) return null;
        // Like the native JS local Date constructor, choose the earlier fall-back instant.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        try
        {
            var wake = new DateTimeOffset(local, offset).ToUniversalTime();
            return wake > confirmedAt ? wake : null;
        }
        catch (ArgumentException) { return null; }
    }
}
