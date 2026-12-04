using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledOccurrenceExpectationTests
{
    [Theory]
    [InlineData("reschedule")]
    [InlineData("prompt")]
    [InlineData("prompt-reverted")]
    [InlineData("disable-reenable")]
    [InlineData("delete-recreate")]
    public void ExactPreviewNeverClaimsAChangedDefinitionAfterReopening(string edit)
    {
        using var fixture = new Fixture();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch.AddHours(1));
        var due = clock.Now.AddMinutes(5);
        const string id = "one-off";
        var original = Open();
        var definition = new ScheduledTaskRecord(id, "Fixture", "original", ScheduleTriggerKind.Once, true, RunAt: due);
        original.Upsert(definition);
        clock.Now = due;
        var expectation = Assert.Single(original.PreviewDueForClaim());
        Assert.Equal(id, expectation.TaskId);
        Assert.Equal(due, expectation.DueAt);

        clock.Now = due.AddSeconds(-1);
        var editor = Open();
        switch (edit)
        {
            case "reschedule":
                due = due.AddMinutes(1);
                editor.Upsert(definition with { RunAt = due });
                break;
            case "prompt":
                editor.Upsert(definition with { Prompt = "updated" });
                break;
            case "prompt-reverted":
                editor.Upsert(definition with { Prompt = "temporarily updated" });
                editor.Upsert(definition);
                break;
            case "disable-reenable":
                Assert.False(editor.SetEnabled(id, false)!.Enabled);
                Assert.True(editor.SetEnabled(id, true)!.Enabled);
                break;
            default:
                Assert.True(editor.Delete(id));
                editor.Upsert(definition);
                break;
        }

        clock.Now = due;
        var restarted = Open();
        Assert.Null(restarted.TryClaimPreviewedDue(expectation));
        Assert.Equal(due, restarted.GetNextDueAt(id));
        var reviewedAgain = Assert.Single(restarted.PreviewDueForClaim());
        Assert.Equal(new ScheduledOccurrence(id, due), editor.TryClaimPreviewedDue(reviewedAgain));
        Assert.Null(Open().TryClaimPreviewedDue(reviewedAgain));
        Assert.Null(Assert.Single(restarted.List()).LastRunAt);

        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(fixture.Database, TimeZoneInfo.Utc, clock);
    }

    [Fact]
    public void LegacyWriterThatDoesNotBumpRevisionStillInvalidatesDifferentReviewedDefinition()
    {
        using var fixture = new Fixture();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var due = clock.Now.AddMinutes(5);
        var service = ScheduledTaskService.OpenLocal(fixture.Database, TimeZoneInfo.Utc, clock);
        service.Upsert(new("task", "Fixture", "old prompt", ScheduleTriggerKind.Once, true, RunAt: due));
        clock.Now = due;
        var stale = Assert.Single(service.PreviewDueForClaim());

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE local_scheduled_tasks SET prompt = 'legacy edit' WHERE task_id = 'task';";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        Assert.Null(service.TryClaimPreviewedDue(stale));
        Assert.Equal(due, service.GetNextDueAt("task"));
        Assert.Equal("legacy edit", Assert.Single(service.List()).Prompt);
        Assert.Equal(new ScheduledOccurrence("task", due), service.TryClaimPreviewedDue(Assert.Single(service.PreviewDueForClaim())));
    }

    [Fact]
    public void PreviewTokenDoesNotApplyToAByteIdenticalCopyOfTheStore()
    {
        using var fixture = new Fixture();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var due = clock.Now.AddMinutes(5);
        var service = ScheduledTaskService.OpenLocal(fixture.Database, TimeZoneInfo.Utc, clock);
        service.Upsert(new("task", "Fixture", "", ScheduleTriggerKind.Once, true, RunAt: due));
        clock.Now = due;
        var token = Assert.Single(service.PreviewDueForClaim());

        var copyPath = Path.ChangeExtension(fixture.Database, ".clone");
        File.Copy(fixture.Database, copyPath);
        var copy = ScheduledTaskService.OpenLocal(copyPath, TimeZoneInfo.Utc, clock);
        Assert.Null(copy.TryClaimPreviewedDue(token));
        Assert.Equal(due, copy.GetNextDueAt("task"));
        Assert.Equal(due, service.GetNextDueAt("task"));
        Assert.Equal(new ScheduledOccurrence("task", due), service.TryClaimPreviewedDue(token));
        Assert.Equal(due, copy.GetNextDueAt("task"));
    }

    [Fact]
    public async Task RepeatedDstHourClaimsOneExactOccurrenceAcrossClockRollbackAndTwoReopenedPollers()
    {
        using var fixture = new Fixture();
        var zone = FixtureZone();
        var due = new DateTimeOffset(2024, 11, 3, 5, 30, 0, TimeSpan.Zero); // First 01:30, still daylight time.
        var clock = new FixtureClock(due.AddHours(-1));
        var service = Open();
        var record = new ScheduledTaskRecord("fold", "Fixture", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: "01:30");
        service.Upsert(record);
        Assert.Equal(due, service.GetNextDueAt(record.TaskId));
        clock.Now = due;
        var expected = Assert.Single(service.PreviewDueForClaim());

        // A reused label does not make different wall-clock rules the same route.
        var wrongRules = TimeZoneInfo.CreateCustomTimeZone(zone.Id, TimeSpan.FromHours(-5), "Other", "Other");
        var wrongZonePoller = ScheduledTaskService.OpenLocal(fixture.Database, wrongRules, clock);
        Assert.Null(wrongZonePoller.TryClaimPreviewedDue(expected));
        Assert.Equal(due, service.GetNextDueAt(record.TaskId));

        clock.Now = due.AddSeconds(-1); // Preview alone never authorizes a claim before the current due time.
        Assert.Null(Open().TryClaimPreviewedDue(expected));
        Assert.Equal(due, Open().GetNextDueAt(record.TaskId));
        clock.Now = due.AddSeconds(1);
        var peer = Open();
        peer.Upsert(record); // Identical definition does not rotate the revision.
        var claims = await Task.WhenAll(new[] { peer, Open() }.Select(poller =>
            Task.Run(() => poller.TryClaimPreviewedDue(expected))));
        Assert.Equal(new ScheduledOccurrence(record.TaskId, due), Assert.Single(claims.OfType<ScheduledOccurrence>()));
        Assert.Single(claims, claim => claim is null);

        clock.Now = due.AddHours(1); // Second 01:30 is not another occurrence.
        var restarted = Open();
        Assert.Empty(restarted.PreviewDueForClaim());
        Assert.Null(restarted.TryClaimPreviewedDue(expected));
        var tomorrow = due.AddDays(1).AddHours(1);
        Assert.Equal(tomorrow, restarted.GetNextDueAt(record.TaskId));
        clock.Now = tomorrow;
        Assert.Null(restarted.TryClaimPreviewedDue(expected));
        Assert.Equal(tomorrow, restarted.GetNextDueAt(record.TaskId));
        Assert.Equal(new ScheduledOccurrence(record.TaskId, tomorrow),
            restarted.TryClaimPreviewedDue(Assert.Single(restarted.PreviewDueForClaim())));
        Assert.Null(Assert.Single(restarted.List()).LastRunAt);

        ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(fixture.Database, zone, clock);
    }

    [Fact]
    public void ExpiredPreviewInTheShiftedSpringSlotDoesNotAdvanceTheSchedule()
    {
        using var fixture = new Fixture();
        var zone = FixtureZone();
        var due = new DateTimeOffset(2024, 3, 10, 7, 30, 0, TimeSpan.Zero); // 02:30 nonexistent, shifted to 03:30.
        var clock = new FixtureClock(due.AddHours(-2));
        var service = ScheduledTaskService.OpenLocal(fixture.Database, zone, clock);
        service.Upsert(new("gap", "Fixture", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: "02:30"));
        Assert.Equal(due, service.GetNextDueAt("gap"));
        clock.Now = due;
        var expected = Assert.Single(service.PreviewDueForClaim());
        clock.Now = due.AddMinutes(11);
        var reopened = ScheduledTaskService.OpenLocal(fixture.Database, zone, clock);
        Assert.Empty(reopened.PreviewDueForClaim());
        Assert.Null(reopened.TryClaimPreviewedDue(expected));
        Assert.Equal(due, reopened.GetNextDueAt("gap"));
        // The intentional poll-by-ID path may still advance a missed slot, without claiming it.
        Assert.Null(reopened.TryClaimDue("gap"));
        Assert.Equal(due.AddDays(1).AddHours(-1), reopened.GetNextDueAt("gap"));
    }

    private static TimeZoneInfo FixtureZone()
    {
        var transitionTime = new DateTime(1, 1, 1, 2, 0, 0);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2024, 1, 1), new DateTime(2024, 12, 31),
            TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(transitionTime, 3, 10),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(transitionTime, 11, 3));
        return TimeZoneInfo.CreateCustomTimeZone("fixture-dst", TimeSpan.FromHours(-5), "Fixture", "Fixture standard",
            "Fixture daylight", [rule]);
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("lc-preview-claim-");
        public string Database => Path.Combine(_folder.FullName, "schedule.db");
        public void Dispose() => _folder.Delete(recursive: true);
    }
}
