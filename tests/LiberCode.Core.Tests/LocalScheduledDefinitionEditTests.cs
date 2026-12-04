using System.Globalization;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalScheduledDefinitionEditTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-schedule-edit-");
    private string Database => Path.Combine(_folder.FullName, "schedule.db");
    private readonly FixtureClock _clock = new(DateTimeOffset.UnixEpoch.AddDays(1));
    private const string Id = "reviewed-task";

    [Fact]
    public async Task TwoReviewedEditsFromIndependentInstancesNeverOverwriteEachOther()
    {
        var left = Open();
        var right = Open();
        left.Upsert(Interval());
        var first = Capture(left);
        var second = Capture(right);
        var expectedDue = left.GetNextDueAt(Id);
        Assert.Equal(first.Revision, second.Revision);
        var edits = new[] { first.Definition with { Title = "new title" }, second.Definition with { Prompt = "new prompt" } };
        var outcomes = await Task.WhenAll(
            Task.Run(() => left.TryApplyLocalDefinitionEdit(first, edits[0])),
            Task.Run(() => right.TryApplyLocalDefinitionEdit(second, edits[1])));
        Assert.Single(outcomes, outcome => outcome == ScheduledDefinitionEditStatus.Updated);
        Assert.Single(outcomes, outcome => outcome == ScheduledDefinitionEditStatus.Stale);

        var reopened = Open();
        Assert.Equal(edits[Array.IndexOf(outcomes, ScheduledDefinitionEditStatus.Updated)], Assert.Single(reopened.List()));
        Assert.NotEqual(first.Revision, Capture(reopened).Revision);
        Assert.Equal(expectedDue, reopened.GetNextDueAt(Id));
        Assert.Empty(reopened.PreviewDue());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleDefinitionCannotBeReusedAfterSameValuesReturnOrRowIsRecreated(bool recreate)
    {
        var service = Open();
        var task = service.Upsert(Interval());
        var old = Capture(service);
        var peer = Open();
        if (recreate)
        {
            Assert.True(peer.Delete(Id));
            peer.Upsert(task);
        }
        else
        {
            Assert.False(peer.SetEnabled(Id, false)!.Enabled);
            Assert.True(peer.SetEnabled(Id, true)!.Enabled);
        }

        var reopened = Open();
        Assert.Equal(old.Definition, Assert.Single(reopened.List()));
        Assert.NotEqual(old.Revision, Capture(reopened).Revision);
        Assert.Equal(ScheduledDefinitionEditStatus.Stale,
            reopened.TryApplyLocalDefinitionEdit(old, old.Definition with { Prompt = "stale prompted edit" }));
        Assert.Equal(task, Assert.Single(reopened.List()));
    }

    [Fact]
    public void MetadataEditAfterPeerClaimsAndCompletesKeepsLiveRuntimeAcrossRestart()
    {
        var due = _clock.Now.AddMinutes(5);
        var service = Open();
        service.Upsert(new(Id, "once", "original", ScheduleTriggerKind.Once, true, RunAt: due));
        var review = Capture(service);
        _clock.Now = due;
        var peer = Open();
        Assert.Equal(new ScheduledOccurrence(Id, due), peer.TryClaimDue(Id));
        Assert.Equal(review.Revision, Capture(peer).Revision); // due advancement is not a definition change

        var completion = due.AddSeconds(3);
        _clock.Now = completion;
        Sql("UPDATE local_scheduled_tasks SET last_run_at = $last WHERE task_id = $id;",
            ("$id", Id), ("$last", completion.ToString("O", CultureInfo.InvariantCulture)));
        var proposed = review.Definition with { Prompt = "reviewed prompt", LastRunAt = DateTimeOffset.UnixEpoch };
        Assert.Equal(ScheduledDefinitionEditStatus.Updated, service.TryApplyLocalDefinitionEdit(review, proposed));

        var reopened = Open();
        var current = Assert.Single(reopened.List());
        Assert.Equal("reviewed prompt", current.Prompt);
        Assert.Equal(completion, current.LastRunAt);
        Assert.Null(reopened.GetNextDueAt(Id));
        Assert.Null(reopened.TryClaimDue(Id));
        Assert.NotEqual(review.Revision, Capture(reopened).Revision);

        _clock.Now = due.AddMinutes(-1);
        reopened.SetEnabled(Id, false);
        reopened.SetEnabled(Id, true);
        _clock.Now = due.AddMinutes(1);
        Assert.Null(Open().TryClaimDue(Id));
    }

    [Fact]
    public void ExpiredOrRetargetedEditHasNoPartialWriteAndNoOpDoesNotRotateRevision()
    {
        var service = Open();
        service.Upsert(Interval());
        var snapshot = Capture(service);
        var schedule = service.GetNextDueAt(Id);
        Assert.Equal(ScheduledDefinitionEditStatus.Invalid,
            service.TryApplyLocalDefinitionEdit(snapshot, snapshot.Definition with { TaskId = "other-task" }));
        Assert.Equal(ScheduledDefinitionEditStatus.Invalid, service.TryApplyLocalDefinitionEdit(snapshot,
            snapshot.Definition with { TriggerKind = ScheduleTriggerKind.Once, RunAt = _clock.Now.AddMinutes(-1), Title = "not saved" }));
        Assert.Equal(ScheduledDefinitionEditStatus.Unchanged, service.TryApplyLocalDefinitionEdit(snapshot,
            snapshot.Definition with { LastRunAt = _clock.Now }));
        var reopened = Open();
        Assert.Equal(snapshot.Definition, Assert.Single(reopened.List()));
        Assert.Equal(snapshot.Revision, Capture(reopened).Revision);
        Assert.Equal(schedule, reopened.GetNextDueAt(Id));
    }

    [Fact]
    public void MigrationBackfillsOneRevisionWithoutChangingClaimStateAndDetectsLegacyPeerEdits()
    {
        var service = Open();
        service.Upsert(Interval());
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.NotNull(service.TryClaimDue(Id));
        var next = service.GetNextDueAt(Id);
        Sql("ALTER TABLE local_scheduled_tasks DROP COLUMN definition_revision;");

        var migrated = Open();
        var snapshot = Capture(migrated);
        Assert.NotEqual(Guid.Empty, snapshot.Revision);
        Assert.Equal(snapshot.Revision, Capture(Open()).Revision);
        Assert.Equal(next, Open().GetNextDueAt(Id));
        Assert.Null(Open().TryClaimDue(Id));

        // An already-running older writer may not know to rotate the new
        // column. The service also compares actual reviewed config values.
        Sql("UPDATE local_scheduled_tasks SET title = 'legacy peer edit' WHERE task_id = $id;", ("$id", Id));
        Assert.Equal(snapshot.Revision, Capture(Open()).Revision);
        Assert.Equal(ScheduledDefinitionEditStatus.Stale, migrated.TryApplyLocalDefinitionEdit(snapshot,
            snapshot.Definition with { Prompt = "do not overwrite peer title" }));
        Assert.Equal("legacy peer edit", Assert.Single(Open().List()).Title);
        Assert.Equal(next, Open().GetNextDueAt(Id));
    }

    [Fact]
    public void ReviewCannotBeAppliedToDifferentStoreOrTimezoneRules()
    {
        var first = Open();
        first.Upsert(Interval());
        var revision = Capture(first);
        var other = ScheduledTaskService.OpenLocal(Path.Combine(_folder.FullName, "other.db"), TimeZoneInfo.Utc, _clock);
        other.Upsert(Interval());
        Assert.Equal(ScheduledDefinitionEditStatus.Stale, other.TryApplyLocalDefinitionEdit(revision,
            revision.Definition with { Title = "wrong store" }));
        Assert.Equal("Task", Assert.Single(other.List()).Title);

        var different = TimeZoneInfo.CreateCustomTimeZone(TimeZoneInfo.Utc.Id, TimeSpan.FromHours(8), "alternate", "alternate");
        var anotherZone = ScheduledTaskService.OpenLocal(Database, different, _clock);
        Assert.Equal(ScheduledDefinitionEditStatus.Stale, anotherZone.TryApplyLocalDefinitionEdit(revision,
            revision.Definition with { Title = "wrong timezone" }));
        Assert.Equal("Task", Assert.Single(first.List()).Title);
        var memoryOnly = new ScheduledTaskService(_clock, TimeZoneInfo.Utc);
        Assert.Null(memoryOnly.CaptureLocalDefinitionEdit(Id));
        Assert.Equal(ScheduledDefinitionEditStatus.NotLocal, memoryOnly.TryApplyLocalDefinitionEdit(revision, revision.Definition));
    }

    private ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, _clock);

    private static ScheduledTaskRecord Interval() =>
        new(Id, "Task", "prompt", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000);

    private static ScheduledDefinitionEditBaseline Capture(ScheduledTaskService service) =>
        Assert.IsType<ScheduledDefinitionEditBaseline>(service.CaptureLocalDefinitionEdit(Id));

    private void Sql(string sql, params (string Name, string Value)[] values)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _folder.Delete(recursive: true);

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
