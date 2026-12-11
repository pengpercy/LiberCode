using System.Globalization;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalScheduledTaskStoreTests
{
    [Fact]
    public async Task ReopenKeepsLateOneOffPendingAndPersistedClaimSurvivesClockRollback()
    {
        using var folder = new FixtureDirectory();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch.AddHours(1));
        var due = clock.Now.AddMinutes(5);
        var definition = new ScheduledTaskRecord("one-off", "Saved task", "Saved prompt", ScheduleTriggerKind.Once, true, RunAt: due);
        var original = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        original.Upsert(definition);
        Assert.Null(original.TryClaimDue(definition.TaskId));

        clock.Now = due.AddDays(2);
        var reopened = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Equal(definition, Assert.Single(reopened.List()));
        Assert.Equal(due, reopened.GetNextDueAt(definition.TaskId));
        Assert.Equal(new ScheduledOccurrence(definition.TaskId, due), Assert.Single(original.PreviewDue()));
        Assert.Equal(new ScheduledOccurrence(definition.TaskId, due), Assert.Single(reopened.PreviewDue()));
        Assert.Null(Assert.Single(reopened.List()).LastRunAt);
        var contenders = await Task.WhenAll(new[] { original, reopened }.Select(service => Task.Run(() =>
            service.TryClaimDue(definition.TaskId))));
        Assert.Equal(new ScheduledOccurrence(definition.TaskId, due), Assert.Single(contenders.OfType<ScheduledOccurrence>()));

        clock.Now = due.AddMinutes(-1);
        var recovered = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        recovered.SetEnabled(definition.TaskId, false);
        recovered.SetEnabled(definition.TaskId, true);
        Assert.Null(Assert.Single(recovered.List()).LastRunAt); // claiming never executes a task
        clock.Now = due.AddMinutes(1);
        Assert.Null(recovered.GetNextDueAt(definition.TaskId));
        Assert.Null(recovered.TryClaimDue(definition.TaskId));
        Assert.Empty(recovered.PreviewDue());
        Assert.True(recovered.Delete(definition.TaskId));
        Assert.Empty(ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock).List());
    }

    [Fact]
    public void UnreadableFutureSlotDoesNotHideNewHealthySchedulesFromTheInventory()
    {
        using var folder = new FixtureDirectory();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch.AddHours(8));
        var store = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Empty(store.PreviewDue());
        Assert.Empty(store.List());
        var future = new ScheduledTaskRecord("future", "Far future", "Fixture", ScheduleTriggerKind.Interval,
            true, IntervalMs: long.MaxValue);
        var near = new ScheduledTaskRecord("near", "Healthy near task", "Fixture", ScheduleTriggerKind.Interval,
            true, IntervalMs: 60_000);
        store.Upsert(future);
        store.Upsert(near);
        var due = clock.Now.AddMinutes(1);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = folder.Database, Pooling = false }.ToString());
        connection.Open();
        const string beyondNativeTime = "10000-01-01T00:00:00.0000000+00:00";
        using var mark = connection.CreateCommand();
        mark.CommandText = "UPDATE local_scheduled_tasks SET next_at = $slot WHERE task_id = 'future';";
        var slot = mark.Parameters.AddWithValue("$slot", beyondNativeTime);
        Assert.Equal(1, mark.ExecuteNonQuery());

        var reopened = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Equal(near, Assert.Single(reopened.List()));
        Assert.Throws<InvalidDataException>(() => reopened.GetNextDueAt(future.TaskId));
        Assert.Empty(reopened.PreviewDue());
        clock.Now = due;
        Assert.Equal(new ScheduledOccurrence(near.TaskId, due), Assert.Single(reopened.PreviewDue()));
        Assert.Equal(new ScheduledOccurrence(near.TaskId, due), reopened.TryClaimDue(near.TaskId));
        Assert.Empty(reopened.PreviewDue());

        using var read = connection.CreateCommand();
        read.CommandText = "SELECT next_at FROM local_scheduled_tasks WHERE task_id = 'future';";
        Assert.Equal(beyondNativeTime, read.ExecuteScalar());
        slot.Value = DBNull.Value;
        Assert.Equal(1, mark.ExecuteNonQuery());
        Assert.Equal(new[] { future, near }, reopened.List().ToArray());
    }

    [Fact]
    public async Task IndependentSqlitePollersClaimEachIntervalAtMostOnceAcrossRestartAndRollback()
    {
        using var folder = new FixtureDirectory();
        var start = DateTimeOffset.UnixEpoch.AddHours(2);
        var clock = new FixtureClock(start);
        var left = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        var right = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        const string taskId = "recurring";
        left.Upsert(new(taskId, "Recurring", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        var firstDue = start.AddMinutes(1);
        clock.Now = start.AddMinutes(4); // Coalesce three elapsed slots instead of replaying them.
        Assert.Equal(new ScheduledOccurrence(taskId, firstDue), Assert.Single(right.PreviewDue()));
        await Race(left, right, firstDue);
        var secondDue = start.AddMinutes(5);

        clock.Now = firstDue.AddSeconds(-1);
        var restarted = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Equal(secondDue, restarted.GetNextDueAt(taskId));
        Assert.Null(restarted.TryClaimDue(taskId));
        clock.Now = secondDue.AddSeconds(-1);
        Assert.Null(left.TryClaimDue(taskId));
        Assert.Null(restarted.TryClaimDue(taskId));
        Assert.Empty(restarted.PreviewDue());

        clock.Now = secondDue;
        await Race(restarted, right, secondDue);
        var final = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Equal(secondDue.AddMinutes(1), final.GetNextDueAt(taskId));
        Assert.Null(final.TryClaimDue(taskId));
        Assert.Null(Assert.Single(final.List()).LastRunAt); // Claim does not execute the task.

        async Task Race(ScheduledTaskService a, ScheduledTaskService b, DateTimeOffset due)
        {
            var mayClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = Poll(a);
            var second = Poll(b);
            mayClaim.SetResult();
            var claimed = await Task.WhenAll(first, second);
            Assert.Equal(new ScheduledOccurrence(taskId, due), Assert.Single(claimed.OfType<ScheduledOccurrence>()));
            Assert.Single(claimed, item => item is null);

            async Task<ScheduledOccurrence?> Poll(ScheduledTaskService service)
            {
                await mayClaim.Task;
                return service.TryClaimDue(taskId);
            }
        }
    }

    [Fact]
    public void FixedTimeRestoresItsPendingSlotAndRequiresItsOriginalTimezone()
    {
        using var folder = new FixtureDirectory();
        var zone = TimeZoneInfo.CreateCustomTimeZone("fixture-utc-plus-eight", TimeSpan.FromHours(8), "Fixture", "Fixture");
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var original = ScheduledTaskService.OpenLocal(folder.Database, zone, clock);
        original.Upsert(new("daily", "Daily", "", ScheduleTriggerKind.FixedTime, true, TimeOfDay: "09:30"));
        var due = clock.Now.AddMinutes(90);
        Assert.Equal(due, original.GetNextDueAt("daily"));

        clock.Now = due.AddMinutes(11);
        var reopened = ScheduledTaskService.OpenLocal(folder.Database, zone, clock);
        Assert.Empty(reopened.PreviewDue());
        var afterPreview = ScheduledTaskService.OpenLocal(folder.Database, zone, clock);
        Assert.Equal(due, afterPreview.GetNextDueAt("daily"));
        clock.Now = due.AddMinutes(10);
        Assert.Equal(new ScheduledOccurrence("daily", due), Assert.Single(afterPreview.PreviewDue()));
        clock.Now = due.AddMinutes(11);
        Assert.Null(reopened.TryClaimDue("daily"));
        Assert.Equal(due.AddDays(1), ScheduledTaskService.OpenLocal(folder.Database, zone, clock).GetNextDueAt("daily"));
        var wrongZone = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Throws<InvalidDataException>(() => wrongZone.GetNextDueAt("daily"));
        Assert.Throws<InvalidDataException>(() => wrongZone.TryClaimDue("daily"));
    }

    [Fact]
    public void PersistentStoreRejectsWebhookSecretsAndInvalidDefinitionsAndFailsClosedOnCorruptDueState()
    {
        using var folder = new FixtureDirectory();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var store = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Throws<ArgumentException>(() => store.Upsert(new("hook", "Webhook", "", ScheduleTriggerKind.Webhook, true,
            WebhookSecret: "unused-fixture-secret")));
        Assert.Throws<ArgumentException>(() => store.Upsert(new("interval", "Bad interval", "", ScheduleTriggerKind.Interval, true,
            IntervalMs: 0)));
        Assert.Throws<ArgumentException>(() => store.Upsert(new("daily", "Bad time", "", ScheduleTriggerKind.FixedTime, true,
            TimeOfDay: "25:00")));
        Assert.Empty(store.List());

        store.Upsert(new("interval", "Valid elapsed interval", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = folder.Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE local_scheduled_tasks SET next_at = 'not an instant' WHERE task_id = 'interval';";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        store.Upsert(new("healthy", "Another elapsed interval", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        clock.Now = clock.Now.AddMinutes(2);
        var reopened = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        // T3's scheduler isolates an unreadable occurrence. A direct targeted
        // claim still rejects the corrupt state and must never run it.
        Assert.Equal("healthy", Assert.Single(reopened.PreviewDue()).TaskId);
        Assert.Throws<InvalidDataException>(() => reopened.TryClaimDue("interval"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledLegacySlotDoesNotBlockHealthyScanOrAdvanceWatermark(bool malformed)
    {
        using var folder = new FixtureDirectory();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var store = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        store.Upsert(new("legacy", "Disabled", "", ScheduleTriggerKind.Interval, false, IntervalMs: 60_000));
        store.Upsert(new("healthy", "Enabled", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        var due = clock.Now.AddMinutes(1);
        var storedSlot = malformed ? "legacy-bad-date" : due.ToString("O", CultureInfo.InvariantCulture);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = folder.Database, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE local_scheduled_tasks SET next_at = $slot WHERE task_id = 'legacy';";
        command.Parameters.AddWithValue("$slot", storedSlot);
        Assert.Equal(1, command.ExecuteNonQuery());

        clock.Now = due;
        var reopened = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        Assert.Null(reopened.GetNextDueAt("legacy"));
        Assert.Equal(new ScheduledOccurrence("healthy", due), Assert.Single(reopened.PreviewDue()));
        Assert.Null(reopened.TryClaimDue("legacy"));
        Assert.Equal(new ScheduledOccurrence("healthy", due), reopened.TryClaimDue("healthy"));

        command.CommandText = "SELECT next_at, processed_due_at FROM local_scheduled_tasks WHERE task_id = 'legacy';";
        using var row = command.ExecuteReader();
        Assert.True(row.Read());
        Assert.Equal(storedSlot, row.GetString(0));
        Assert.True(row.IsDBNull(1));
    }

    [Fact]
    public void ClaimRereadsEnabledStateAfterPeerDisablesPreviewedOccurrence()
    {
        using var folder = new FixtureDirectory();
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var poller = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        var editor = ScheduledTaskService.OpenLocal(folder.Database, TimeZoneInfo.Utc, clock);
        poller.Upsert(new("interval", "Task", "", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000));
        clock.Now = clock.Now.AddMinutes(1);
        var stale = Assert.Single(poller.PreviewDue());
        Assert.False(editor.SetEnabled(stale.TaskId, false)!.Enabled);
        Assert.Null(poller.TryClaimDue(stale.TaskId));
        Assert.Null(editor.GetNextDueAt(stale.TaskId));
        Assert.True(editor.SetEnabled(stale.TaskId, true)!.Enabled);
        Assert.Null(poller.TryClaimDue(stale.TaskId)); // Re-enable schedules a fresh slot, not the old preview.
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Equal(new ScheduledOccurrence(stale.TaskId, clock.Now), poller.TryClaimDue(stale.TaskId));
        Assert.Null(editor.TryClaimDue(stale.TaskId));
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-schedule-store-");
        public string Database => Path.Combine(_directory.FullName, "schedule.db");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
