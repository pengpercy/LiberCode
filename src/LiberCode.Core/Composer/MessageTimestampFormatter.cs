using System.Globalization;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Composer;

/// <summary>Compact timestamp for author or assistant message actions, not work or activity logs.</summary>
public sealed partial class MessageTimestampFormatter(
    Func<DateTimeOffset> clock, Func<TimeZoneInfo> timeZone, Func<CultureInfo> language, Func<bool?> prefer24Hours)
{
    public string Format(string value)
    {
        var zone = timeZone();
        var now = TimeZoneInfo.ConvertTime(clock(), zone);
        var culture = language();
        var use24Hours = prefer24Hours() ?? Uses24Hours(culture);
        var clockPattern = use24Hours ? "HH:mm" :
            PeriodFirst(culture) ? "tt h:mm" : "h:mm tt";

        // Legacy local records can carry a time with no recoverable calendar date.
        if (TimeOnly.TryParseExact(value, ["HH:mm", "H:mm", "h:mm tt"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var legacyTime))
            return legacyTime.ToString(clockPattern, culture);

        DateTimeOffset local;
        if (value.Contains('T') && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            local = TimeZoneInfo.ConvertTime(time, zone);
        else if (DateTime.TryParseExact(FormattableString.Invariant($"{now.Year:0000}-{value}"),
            "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var legacy))
            local = new DateTimeOffset(legacy, zone.GetUtcOffset(legacy));
        else return "";

        var text = local.ToString(clockPattern, culture);
        var calendar = culture.DateTimeFormat.Calendar;
        var localDate = local.DateTime;
        var today = now.DateTime;
        var sameYear = calendar.GetEra(localDate) == calendar.GetEra(today) &&
            calendar.GetYear(localDate) == calendar.GetYear(today);
        if (sameYear && calendar.GetMonth(localDate) == calendar.GetMonth(today) &&
            calendar.GetDayOfMonth(localDate) == calendar.GetDayOfMonth(today)) return text;
        return local.ToString(NumericDatePattern(culture, sameYear), culture) + " " + text;
    }

    public static bool Uses24Hours(CultureInfo culture) =>
        ClockPatternPart().Replace(culture.DateTimeFormat.ShortTimePattern, "").Contains('H');

    private static bool PeriodFirst(CultureInfo culture) =>
        culture.DateTimeFormat.ShortTimePattern.TrimStart().StartsWith("tt", StringComparison.Ordinal);

    private static string NumericDatePattern(CultureInfo culture, bool omitYear)
    {
        if (omitYear && culture.TwoLetterISOLanguageName == "zh") return "M'月'd'日'";
        var pattern = culture.DateTimeFormat.ShortDatePattern;
        if (omitYear)
            pattern = YearPart().Replace(pattern, "").TrimStart(' ', '/', '-', '.').TrimEnd(' ', '/', '-');
        else
            pattern = YearPart().Replace(pattern, match => match.Value.EndsWith('年') ? "yyyy年" : "yyyy");
        return NumericPart().Replace(pattern, match => match.Value[..1]);
    }

    [GeneratedRegex("(['\"]).*?\\1")]
    private static partial Regex ClockPatternPart();

    [GeneratedRegex("y+(?:年)?")]
    private static partial Regex YearPart();

    [GeneratedRegex("M+|d+")]
    private static partial Regex NumericPart();
}
