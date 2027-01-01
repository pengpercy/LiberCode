using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadSnoozed.test.ts:253. Native deterministic Core helper,
    // no host time/timezone change, database, scheduler or snooze action.
    internal static void NativeSnoozePresetOrder253()
    {
        SidebarSnoozePreset[] frozen =
        [
            new(SidebarSnoozeMode.Monday, 18 * 60),
            new(SidebarSnoozeMode.Tomorrow, 21 * 60),
            new(SidebarSnoozeMode.After, 360),
            new(SidebarSnoozeMode.After, 180),
        ];
        var source = frozen.ToArray();
        const string serialized = "4:1080;2:1260;0:360;0:180";
        Require(SidebarSnoozePresets.Write(frozen) == serialized &&
            SidebarSnoozePresets.Read(serialized) is { } parsed && parsed.SequenceEqual(source),
            "exact frozen custom rows remain in source order through existing local representation");
        string[] labels = ["In 3 hours 23:00", "In 6 hours Thu 2:00",
            "Tomorrow 21:00", "Next week Mon 18:00"];
        var east = TimeZoneInfo.CreateCustomTimeZone("Snooze-order-253-fixture-UTC+08",
            TimeSpan.FromHours(8), "Fixture +08", "Fixture +08");
        foreach (var zone in new[] { TimeZoneInfo.Utc, east })
        {
            var localStart = new DateTime(2026, 4, 8, 20, 0, 0, DateTimeKind.Unspecified);
            var now = new DateTimeOffset(localStart, zone.GetUtcOffset(localStart));
            Require(now.DayOfWeek == DayOfWeek.Wednesday, "exact frozen Wednesday local 20:00");
            var resolved = SidebarSnoozePresets.Resolve(frozen, now, zone, english: true);
            var expected = new[]
            {
                now.AddHours(3), now.AddHours(6),
                Local(2026, 4, 9, 21, zone), Local(2026, 4, 13, 18, zone)
            };
            Require(resolved.Count == 4 && resolved.Select(choice => choice.Label).SequenceEqual(labels) &&
                resolved.Select(choice => choice.Preset).SequenceEqual([source[3], source[2], source[1], source[0]]) &&
                resolved.Select(choice => choice.Wake).SequenceEqual(expected) &&
                resolved.Zip(resolved.Skip(1), (left, right) => left.Wake < right.Wake).All(ordered => ordered),
                "native existing pure helper resolves exact frozen four labels and increasing actual wake instants");
            Require(resolved.Select(choice => TimeZoneInfo.ConvertTime(choice.Wake, zone).DateTime)
                .SequenceEqual(expected.Select(wake => TimeZoneInfo.ConvertTime(wake, zone).DateTime)) &&
                frozen.SequenceEqual(source) && SidebarSnoozePresets.Write(frozen) == serialized,
                "explicit timezone conversion and sorting never mutate the original preset document");
            Console.WriteLine($"Native snooze preset order 253 zone: {zone.Id}; exact labels={string.Join("|", resolved.Select(choice => choice.Label))}.");
        }

        // Adjacent native helper control only: past today's times are
        // omitted; the same Monday is next week. No actual snooze/Undo.
        var monday = new DateTimeOffset(2026, 4, 13, 18, 30, 0, TimeSpan.Zero);
        SidebarSnoozePreset[] expired =
        [
            new(SidebarSnoozeMode.Today, 18 * 60),
            new(SidebarSnoozeMode.Monday, 9 * 60)
        ];
        var remaining = SidebarSnoozePresets.Resolve(expired, monday, TimeZoneInfo.Utc, english: true);
        Require(remaining is [var next] && next.Preset == expired[1] &&
            next.Wake == new DateTimeOffset(2026, 4, 20, 9, 0, 0, TimeSpan.Zero) &&
            next.Label == "Next week Mon 9:00",
            "existing adjacent future-calendar rule leaves only the next Monday");
        Console.WriteLine("Native snooze preset order 253 control: expired Today omitted and same Monday resolves to next week, without scheduling.");
        Console.WriteLine("Native snooze preset order 253 accepted: exact frozen four labels and wake order in two explicit zones, unchanged source and no scheduling.");

        static DateTimeOffset Local(int year, int month, int day, int hour, TimeZoneInfo zone)
        {
            var local = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
            return new(local, zone.GetUtcOffset(local));
        }
    }
}
