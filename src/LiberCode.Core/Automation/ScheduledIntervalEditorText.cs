using System.Globalization;

namespace LiberCode.Core.Automation;

/// <summary>Minute text for the local editor. Persisted schedules use whole milliseconds.</summary>
public static class ScheduledIntervalEditorText
{
    private const long MillisecondsPerMinute = 60_000;

    public static string Format(long? intervalMilliseconds)
    {
        var duration = intervalMilliseconds ?? MillisecondsPerMinute;
        if (duration is > 0 and < MillisecondsPerMinute) return "1";
        // Within the editor's existing Int32 minute range the original millisecond
        // count is exactly representable and the division error is below half a ms.
        return (duration / (double)MillisecondsPerMinute).ToString("R", CultureInfo.InvariantCulture);
    }

    public static long? ParseMilliseconds(string value)
    {
        var text = value.Trim();
        // A single decimal mark, never a group separator, sign or exponent.
        // Allow at most 28 digits with a decimal mark so decimal parsing cannot round it up to one minute.
        if (text.Length is 0 or > 29 || !char.IsAsciiDigit(text[0]) || !char.IsAsciiDigit(text[^1]))
            return null;
        var separator = false;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c)) continue;
            if (separator || c is not ('.' or ',')) return null;
            separator = true;
        }
        if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var minutes) || minutes is < 1 or > int.MaxValue)
            return null;

        return (long)decimal.Round(minutes * MillisecondsPerMinute, 0, MidpointRounding.AwayFromZero);
    }
}
