using System.Globalization;

namespace LiberCode.Core.Orchestration;

public enum SidebarSnoozeMode { After, Today, Tomorrow, Sunday, Monday, Tuesday, Wednesday, Thursday, Friday, Saturday }

public readonly record struct SidebarSnoozePreset(SidebarSnoozeMode Mode, int Minutes)
{
    public bool IsValid => Mode == SidebarSnoozeMode.After
        ? Minutes is >= 1 and <= 10_080
        : (int)Mode >= (int)SidebarSnoozeMode.Today && (int)Mode <= (int)SidebarSnoozeMode.Saturday && Minutes is >= 0 and < 1440;
}

public readonly record struct SidebarSnoozeChoice(SidebarSnoozePreset Preset, DateTimeOffset Wake, string Label);

public static class SidebarSnoozePresets
{
    public const int MaxRows = 8;
    public const string SettingKey = "sidebar.snooze-presets.v1";
    public const string Defaults = "default";

    public static SidebarSnoozePreset[]? Read(string? value)
    {
        if (value is null or Defaults || value.Length > 100) return null;
        if (value.Length == 0) return [];
        var parts = value.Split(';');
        if (parts.Length > MaxRows) return null;
        var rows = new SidebarSnoozePreset[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var fields = parts[i].Split(':');
            if (fields.Length != 2 ||
                !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var mode) ||
                !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)) return null;
            var row = new SidebarSnoozePreset((SidebarSnoozeMode)mode, minutes);
            if (!row.IsValid) return null;
            rows[i] = row;
        }
        return Write(rows) == value ? rows : null;
    }

    public static string Write(IReadOnlyList<SidebarSnoozePreset> rows)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows.Count, MaxRows);
        if (!rows.All(row => row.IsValid)) throw new ArgumentException("Invalid snooze preset.", nameof(rows));
        return string.Join(";", rows.Select(row => FormattableString.Invariant($"{(int)row.Mode}:{row.Minutes}")));
    }

    public static DateTimeOffset? Wake(SidebarSnoozePreset row, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!row.IsValid) return null;
        try
        {
            if (row.Mode == SidebarSnoozeMode.After) return now.AddMinutes(row.Minutes);
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var ahead = row.Mode switch
            {
                SidebarSnoozeMode.Today => 0,
                SidebarSnoozeMode.Tomorrow => 1,
                _ => ((int)row.Mode - (int)SidebarSnoozeMode.Sunday - (int)local.DayOfWeek + 7) % 7
            };
            if (ahead == 0 && (int)row.Mode >= (int)SidebarSnoozeMode.Sunday) ahead = 7;
            var date = local.Date.AddDays(ahead).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var time = new TimeOnly(row.Minutes / 60, row.Minutes % 60).ToString("HH:mm", CultureInfo.InvariantCulture);
            return CustomThreadSnooze.FromLocalCalendar(date, time, now, zone);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public static IReadOnlyList<SidebarSnoozeChoice> Resolve(IReadOnlyList<SidebarSnoozePreset> rows,
        DateTimeOffset now, TimeZoneInfo zone, bool english)
    {
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var culture = CultureInfo.GetCultureInfo(english ? "en-GB" : "zh-CN");
        var choices = new List<SidebarSnoozeChoice>();
        foreach (var row in rows.Take(MaxRows))
        {
            if (Wake(row, now, zone) is not { } wake) continue;
            var local = TimeZoneInfo.ConvertTime(wake, zone);
            var ahead = (local.Date - localNow.Date).Days;
            var duration = row.Minutes % 60 == 0 ? row.Minutes / 60 : row.Minutes;
            var label = row.Mode == SidebarSnoozeMode.After
                ? english ? row.Minutes % 60 == 0
                    ? $"In {duration} hour{(duration == 1 ? "" : "s")}"
                    : $"In {duration} minute{(duration == 1 ? "" : "s")}"
                    : row.Minutes % 60 == 0 ? $"{duration} 小时后" : $"{duration} 分钟后"
                : ahead switch
                {
                    0 when row.Minutes < 720 => english ? "This morning" : "今天上午",
                    0 when row.Minutes < 1020 => english ? "This afternoon" : "今天下午",
                    0 => english ? "This evening" : "今天晚上",
                    1 => english ? "Tomorrow" : "明天",
                    _ when row.Mode == SidebarSnoozeMode.Monday => english ? "Next week" : "下周",
                    _ => (ahead == 7 ? (english ? "Next " : "下周") : "") + local.ToString("dddd", culture)
                };
            var clock = english ? "H:mm" : "HH:mm";
            var pattern = ahead > 0 && (row.Mode == SidebarSnoozeMode.After || ahead > 1 && row.Mode == SidebarSnoozeMode.Monday)
                ? "ddd " + clock : clock;
            choices.Add(new(row, wake, label + " " + local.ToString(pattern, culture)));
        }
        return choices.OrderBy(choice => choice.Wake.ToUnixTimeSeconds() / 60)
            .DistinctBy(choice => choice.Wake.ToUnixTimeSeconds() / 60).ToArray();
    }
}
