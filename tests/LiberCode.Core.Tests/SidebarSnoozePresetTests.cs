using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SidebarSnoozePresetTests
{
    [Fact]
    public void ResolvesTheFrozenFourChoicesInWakeOrder()
    {
        SidebarSnoozePreset[] presets = [new(SidebarSnoozeMode.Monday, 1080), new(SidebarSnoozeMode.Tomorrow, 1260),
            new(SidebarSnoozeMode.After, 360), new(SidebarSnoozeMode.After, 180)];
        var now = new DateTimeOffset(2026, 4, 8, 20, 0, 0, TimeSpan.Zero);
        var resolved = SidebarSnoozePresets.Resolve(SidebarSnoozePresets.Read(SidebarSnoozePresets.Write(presets))!,
            now, TimeZoneInfo.Utc, english: true);
        CriticallyValidateChoices(resolved);
        Assert.Equal(now.AddHours(6), resolved[1].Wake);
    }

    private static void CriticallyValidateChoices(IReadOnlyList<SidebarSnoozeChoice> choices) =>
        Assert.Equal(new[] { "In 3 hours 23:00", "In 6 hours Thu 2:00", "Tomorrow 21:00", "Next week Mon 18:00" },
            choices.Select(choice => choice.Label));

    [Theory]
    [InlineData("0:0")]
    [InlineData("0:10081")]
    [InlineData("10:1440")]
    [InlineData("11:60")]
    [InlineData("00:3")]
    [InlineData("0:1;0:1;0:1;0:1;0:1;0:1;0:1;0:1;0:1")]
    public void RejectsInvalidOrUnboundedSerializedPresets(string value) => Assert.Null(SidebarSnoozePresets.Read(value));

    [Fact]
    public void KeepsFirstEqualMinuteAndExpiresTodaysPastOption()
    {
        var now = new DateTimeOffset(2026, 4, 13, 18, 30, 45, TimeSpan.Zero);
        var duration = new SidebarSnoozePreset(SidebarSnoozeMode.After, 30);
        var rows = SidebarSnoozePresets.Resolve([new(SidebarSnoozeMode.Today, 18 * 60), duration,
            new(SidebarSnoozeMode.Today, 19 * 60), new(SidebarSnoozeMode.Monday, 9 * 60)], now, TimeZoneInfo.Utc, true);
        Assert.Equal(2, rows.Count);
        Assert.Equal(duration, rows[0].Preset);
        Assert.Equal(new DateTimeOffset(2026, 4, 20, 9, 0, 0, TimeSpan.Zero), rows[1].Wake);
        Assert.Equal(now.AddMinutes(32), SidebarSnoozePresets.Wake(duration, now.AddMinutes(2), TimeZoneInfo.Utc));
    }

    [Fact]
    public void PersistsOnlyOnePreferenceAndRejectsStaleMissingOrChangedWrites()
    {
        var folder = Directory.CreateTempSubdirectory("lc-core-presets-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.db");
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            first.WriteSetting("unrelated", "keep");
            Assert.True(first.TryWriteSidebarSnoozePresets(null, "0:30"));
            Assert.False(second.TryWriteSidebarSnoozePresets(null, "0:60"));
            Assert.True(second.TryWriteSidebarSnoozePresets("0:30", "0:60"));
            Assert.False(first.TryWriteSidebarSnoozePresets("0:30", "0:90"));
            Assert.False(first.TryWriteSidebarSnoozePresets("0:60", "0:0"));
            Assert.Equal("0:60", first.ReadSetting(SidebarSnoozePresets.SettingKey));
            Assert.Equal("keep", first.ReadSetting("unrelated"));
        }
        finally { folder.Delete(recursive: true); }
    }
}
