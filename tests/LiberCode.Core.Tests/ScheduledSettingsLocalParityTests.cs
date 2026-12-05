using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledSettingsLocalParityTests
{
    [Fact]
    public void WeeklyScheduleSkipsUnselectedDaysAndPersistsItsTarget()
    {
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "schedule.db");
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero)); // Saturday
        var store = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc, clock);
        var saved = store.Upsert(new("", "Audit", "Summarize the workspace", ScheduleTriggerKind.FixedTime, true,
            TimeOfDay: "09:00", WeekdayMask: (1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Wednesday),
            ProjectId: "workspace", ProviderId: "local", ModelId: "test", ProviderDriver: "Codex", DestinationThreadId: "conversation"));
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), Assert.Single(store.ListOverview()).NextAt);
        clock.Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        var expected = Assert.Single(store.PreviewDueForClaim());
        Assert.NotNull(store.TryClaimPreviewedDue(expected));
        var reopened = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc, clock);
        Assert.Null(reopened.TryClaimPreviewedDue(expected));
        var row = Assert.Single(reopened.ListOverview());
        Assert.Equal(saved, row.Task);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero), row.NextAt);
    }

    [Fact]
    public void DefinitionEditsPreserveLatestRunAndStaleActionsDoNotOverwriteIt()
    {
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "schedule.db");
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
        var first = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc, clock);
        var second = ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc, clock);
        var saved = first.Upsert(new("", "Before", "Prompt", ScheduleTriggerKind.Interval, false, IntervalMs: 60_000,
            ProjectId: "p", ProviderId: "provider", ModelId: "m", ProviderDriver: "Codex"));
        var reviewed = first.CaptureLocalDefinitionEdit(saved.TaskId)!;
        Assert.True(second.TryStartLocalRun(reviewed, "first-thread", clock.Now));
        Assert.Equal(ScheduledDefinitionEditStatus.Updated,
            first.TryApplyLocalDefinitionEdit(reviewed, saved with { Title = "After" }));
        Assert.False(second.TryDeleteLocalDefinition(reviewed));
        Assert.False(second.TryStartLocalRun(reviewed, "stale-thread", clock.Now));
        Assert.True(second.FinishLocalRun(saved.TaskId, "first-thread", clock.Now, "completed"));
        var final = Assert.Single(first.ListOverview()).Task;
        Assert.Equal("After", final.Title);
        Assert.Equal("first-thread", final.LastThreadId);
        Assert.Equal("completed", final.LastRunStatus);
        Assert.False(final.Enabled);
        Assert.False(first.FinishLocalRun(saved.TaskId, "first-thread", clock.Now, "failed"));
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("liber-scheduled-ui-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
