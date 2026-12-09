using System.Globalization;

namespace LiberCode.Core.Automation;

/// <summary>Formats the interval for the whole-minute schedule editor without changing the stored duration.</summary>
public static class ScheduledIntervalEditorText
{
    private const long MillisecondsPerMinute = 60_000;

    public static string Format(long? intervalMilliseconds)
    {
        var duration = intervalMilliseconds ?? MillisecondsPerMinute;
        var minutes = duration is > 0 and < MillisecondsPerMinute ? 1 : duration / MillisecondsPerMinute;
        return minutes.ToString(CultureInfo.InvariantCulture);
    }
}
