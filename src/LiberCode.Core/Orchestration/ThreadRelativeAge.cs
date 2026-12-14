using System.Globalization;

namespace LiberCode.Core.Orchestration;

/// <summary>The age label and the next change share one elapsed-time calculation.</summary>
public readonly record struct ThreadRelativeAge(int Count, long UnitTicks, int MillisecondsUntilChange)
{
    public string CompactLabel => Count == 0 ? "<1m" : Count.ToString(CultureInfo.InvariantCulture) +
        (UnitTicks == TimeSpan.TicksPerMinute ? "m" : UnitTicks == TimeSpan.TicksPerHour ? "h" : "d");

    public static ThreadRelativeAge At(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var elapsed = (now - timestamp).Ticks;
        var unit = elapsed < TimeSpan.TicksPerHour ? TimeSpan.TicksPerMinute :
            elapsed < TimeSpan.TicksPerDay ? TimeSpan.TicksPerHour : TimeSpan.TicksPerDay;
        var count = Math.Max(0, elapsed) / unit;
        // A future timestamp stays below one minute. Bound the delay and round
        // up so even a fractional millisecond never schedules a zero-delay spin.
        var remaining = Math.Min(TimeSpan.TicksPerDay, (count + 1) * unit - elapsed);
        return new((int)count, unit, (int)((remaining + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond));
    }
}
