using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledTaskStructuralEqualityBoundaryTests
{
    [Fact]
    public void EquivalentIntervalEditsRetainDueSlotButInvalidateReviewedDefinition()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddHours(1));
        var service = new ScheduledTaskService(clock, TimeZoneInfo.Utc);
        var original = new ScheduledTaskRecord("schedule", "Local test schedule", "",
            ScheduleTriggerKind.Interval, true, IntervalMs: 60_000);
        var due = clock.Now.AddMinutes(1);
        service.Upsert(original);
        clock.Now = due;
        var reviewed = Assert.Single(service.PreviewDueForClaim());
        Assert.True(service.IsCurrentPreviewedDue(reviewed));
        Assert.Equal(due, reviewed.DueAt);

        var shorter = original with { IntervalMs = 30_000 };
        service.Upsert(shorter);
        Assert.Equal(due, service.GetNextDueAt(original.TaskId));
        Assert.Equal(shorter, Assert.Single(service.List()));
        Assert.False(service.IsCurrentPreviewedDue(reviewed));
        var newReview = Assert.Single(service.PreviewDueForClaim());
        Assert.Equal(due, newReview.DueAt);
        Assert.True(service.IsCurrentPreviewedDue(newReview));

        service.Upsert(original);
        Assert.Equal(due, service.GetNextDueAt(original.TaskId));
        Assert.False(service.IsCurrentPreviewedDue(reviewed));
        Assert.False(service.IsCurrentPreviewedDue(newReview));
        Assert.True(service.IsCurrentPreviewedDue(Assert.Single(service.PreviewDueForClaim())));
        Assert.Null(Assert.Single(service.List()).LastRunAt);
    }

    [Fact]
    public void PersistedEquivalentIntervalRetainsSlotAcrossReopenAndInvalidZeroCannotReplaceIt()
    {
        var root = Directory.CreateTempSubdirectory("libercode-schedule-equality-");
        try
        {
            var path = Path.Combine(root.FullName, "schedule.db");
            var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddHours(1));
            ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(path, TimeZoneInfo.Utc, clock);
            var original = new ScheduledTaskRecord("schedule", "Local test schedule", "",
                ScheduleTriggerKind.Interval, true, IntervalMs: 60_000);
            var due = clock.Now.AddMinutes(1);
            Open().Upsert(original);
            clock.Now = clock.Now.AddSeconds(20);
            var shorter = original with { IntervalMs = 30_000 };
            Open().Upsert(shorter);
            var reopened = Open();
            Assert.Equal(due, reopened.GetNextDueAt(original.TaskId));
            Assert.Equal(shorter, Assert.Single(reopened.List()));
            var invalid = shorter with { IntervalMs = 0 };
            Assert.Equal(ScheduledDefinitionStatus.Invalid, reopened.PreviewDefinition(invalid).Status);
            Assert.Throws<ArgumentException>(() => reopened.Upsert(invalid));
            Assert.Equal(due, Open().GetNextDueAt(original.TaskId));
            Assert.Equal(shorter, Assert.Single(Open().List()));
            clock.Now = due;
            Assert.Equal(due, Assert.Single(Open().PreviewDue()).DueAt);
            Assert.Null(Assert.Single(Open().List()).LastRunAt);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
