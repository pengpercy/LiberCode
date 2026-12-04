using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledDefinitionPreviewTests
{
    [Fact]
    public void DefinitionPreviewDoesNotInventOccurrencesForExpiredOrInvalidInput()
    {
        var now = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
        var clock = new FixtureClock(now);
        var service = new ScheduledTaskService(clock);
        var template = new ScheduledTaskRecord("", "Draft", "Not dispatched", ScheduleTriggerKind.Once, true);
        Check(template with { RunAt = now.AddDays(-5) }, ScheduledDefinitionStatus.Expired);
        Check(template with { RunAt = now }, ScheduledDefinitionStatus.Expired);
        Check(template, ScheduledDefinitionStatus.Invalid);
        Check(template with { RunAt = now.AddHours(-1), Enabled = false }, ScheduledDefinitionStatus.Disabled);
        Check(template with { RunAt = now.AddHours(-1), LastRunAt = now }, ScheduledDefinitionStatus.AlreadyProcessed);
        Check(template with { TriggerKind = ScheduleTriggerKind.Interval, IntervalMs = 0 }, ScheduledDefinitionStatus.Invalid);
        Check(template with { TriggerKind = ScheduleTriggerKind.FixedTime, TimeOfDay = "24:00" }, ScheduledDefinitionStatus.Invalid);
        Check(template with { TriggerKind = ScheduleTriggerKind.Webhook }, ScheduledDefinitionStatus.Invalid);
        Check(template with { TriggerKind = (ScheduleTriggerKind)123 }, ScheduledDefinitionStatus.Invalid);
        Check(template with { RunAt = now.AddHours(1), WebhookSecret = "unused-fixture-only" }, ScheduledDefinitionStatus.Invalid);
        Check(template with { TriggerKind = ScheduleTriggerKind.Interval, IntervalMs = long.MaxValue },
            ScheduledDefinitionStatus.NoRepresentableOccurrence);
        Assert.Empty(service.List());

        void Check(ScheduledTaskRecord definition, ScheduledDefinitionStatus expected)
        {
            var preview = service.PreviewDefinition(definition);
            Assert.Equal(expected, preview.Status);
            Assert.Null(preview.NextAt);
        }
    }

    [Fact]
    public void ReadyDefinitionSamplesClockOnceAndReturnsOnlyFutureUtcInstants()
    {
        var now = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
        var clock = new FixtureClock(now);
        var zone = TimeZoneInfo.CreateCustomTimeZone("fixture-utc-plus-eight", TimeSpan.FromHours(8), "Fixture", "Fixture");
        var service = new ScheduledTaskService(clock, zone);
        var template = new ScheduledTaskRecord("", "Draft", "Not dispatched", ScheduleTriggerKind.Once, true);
        Check(template with { RunAt = now.AddMinutes(2).ToOffset(zone.BaseUtcOffset) }, now.AddMinutes(2));
        Check(template with { TriggerKind = ScheduleTriggerKind.Interval, IntervalMs = 20 }, now.AddMinutes(1));
        Check(template with { TriggerKind = ScheduleTriggerKind.FixedTime, TimeOfDay = "17:00" }, now.AddDays(1));
        Check(template with { TriggerKind = ScheduleTriggerKind.FixedTime, TimeOfDay = "17:15" }, now.AddMinutes(15));
        Assert.Empty(service.List());

        void Check(ScheduledTaskRecord definition, DateTimeOffset expected)
        {
            var reads = clock.Reads;
            var preview = service.PreviewDefinition(definition);
            Assert.Equal(reads + 1, clock.Reads);
            Assert.Equal(new ScheduledDefinitionPreview(ScheduledDefinitionStatus.Ready, expected), preview);
            Assert.Equal(TimeSpan.Zero, preview.NextAt!.Value.Offset);
            Assert.True(preview.NextAt.Value > now);
        }
    }

    [Fact]
    public void ExpiredDraftPreviewDoesNotConsumePreviouslyRegisteredOverdueOccurrenceAcrossReopen()
    {
        var root = Directory.CreateTempSubdirectory("libercode-definition-preview-");
        try
        {
            var database = Path.Combine(root.FullName, "schedule.db");
            var now = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
            var clock = new FixtureClock(now);
            var service = ScheduledTaskService.OpenLocal(database, TimeZoneInfo.Utc, clock);
            var due = now.AddMinutes(15);
            var record = new ScheduledTaskRecord("already-registered", "Existing", "Not dispatched", ScheduleTriggerKind.Once, true, RunAt: due);
            service.Upsert(record);

            clock.Now = due.AddDays(2);
            var reopened = ScheduledTaskService.OpenLocal(database, TimeZoneInfo.Utc, clock);
            Assert.Equal(new ScheduledDefinitionPreview(ScheduledDefinitionStatus.Expired),
                reopened.PreviewDefinition(record with { Title = "Edited, not saved" }));

            var independent = ScheduledTaskService.OpenLocal(database, TimeZoneInfo.Utc, clock);
            Assert.Equal(record, Assert.Single(independent.List()));
            Assert.Equal(due, independent.GetNextDueAt(record.TaskId));
            Assert.Equal(new ScheduledOccurrence(record.TaskId, due), Assert.Single(independent.PreviewDue()));
            Assert.Null(Assert.Single(independent.List()).LastRunAt);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow() { Reads++; return Now; }
    }
}
