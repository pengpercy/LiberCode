using System.Diagnostics;
using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledWorkerLeaseTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("libercode-scheduled-worker-").FullName;
    private string Database => Path.Combine(_folder, "schedules.sqlite");

    [Fact]
    public void RolesAreExclusivePerDatabaseAndIndependentOfEachOther()
    {
        Assert.False(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Foreground));
        using var foreground = ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Foreground);
        Assert.NotNull(foreground);
        Assert.True(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Foreground));
        Assert.Null(ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Foreground));
        Assert.False(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Worker));
        using var worker = ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Worker);
        Assert.NotNull(worker);
        Assert.Null(ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Worker));
        using var other = ScheduledWorkerLease.TryAcquire(Path.Combine(_folder, "other.sqlite"), ScheduledWorkerRole.Worker);
        Assert.NotNull(other);

        foreground.Dispose();
        Assert.False(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Foreground));
        Assert.True(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Worker));
    }

    [Fact]
    public void FilesystemAliasesDoNotCreateAnIndependentRole()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var realFolder = Directory.CreateDirectory(Path.Combine(_folder, "real")).FullName;
        var linkedFolder = Directory.CreateSymbolicLink(Path.Combine(_folder, "dir-link"), realFolder).FullName;
        var database = Path.Combine(realFolder, "scheduler.sqlite");
        File.WriteAllText(database, "");
        var fileAlias = File.CreateSymbolicLink(Path.Combine(_folder, "db-link"), database).FullName;
        using var lease = ScheduledWorkerLease.TryAcquire(database, ScheduledWorkerRole.Worker);
        Assert.NotNull(lease);
        Assert.True(ScheduledWorkerLease.IsHeld(Path.Combine(linkedFolder, "scheduler.sqlite"), ScheduledWorkerRole.Worker));
        Assert.True(ScheduledWorkerLease.IsHeld(fileAlias, ScheduledWorkerRole.Worker));
    }

    [Fact]
    public async Task LinuxWorkerLeaseSurvivesNativeContentionAndReleasesOnChildExit()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/flock")) return;
        var lockPath = Database + ".worker.lock";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using (var managed = ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Worker))
        {
            Assert.NotNull(managed);
            using var blocked = StartFlock("/bin/true");
            await blocked.WaitForExitAsync(timeout.Token);
            Assert.Equal(1, blocked.ExitCode);
        }

        using (var child = StartFlock("/bin/cat"))
        {
            try
            {
                await child.StandardInput.WriteLineAsync("lease-ready");
                await child.StandardInput.FlushAsync(timeout.Token);
                Assert.Equal("lease-ready", await child.StandardOutput.ReadLineAsync(timeout.Token));
                Assert.Null(ScheduledWorkerLease.TryAcquire(Database, ScheduledWorkerRole.Worker));
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync(timeout.Token);
            }
        }
        Assert.False(ScheduledWorkerLease.IsHeld(Database, ScheduledWorkerRole.Worker));
        Assert.True(File.Exists(lockPath)); // Never unlink a sidecar to release it.

        Process StartFlock(string program) => Process.Start(new ProcessStartInfo("/usr/bin/flock")
        {
            ArgumentList = { "-n", "-F", lockPath, program },
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false
        })!;
    }

    [Fact]
    public void UnavailableOrInvalidPathsFailClosed()
    {
        var missing = Path.Combine(_folder, "missing", "schedules.sqlite");
        Assert.Null(ScheduledWorkerLease.TryAcquire(missing, ScheduledWorkerRole.Worker));
        Assert.True(ScheduledWorkerLease.IsHeld(missing, ScheduledWorkerRole.Worker));
        Assert.True(ScheduledWorkerLease.IsHeld(Database, (ScheduledWorkerRole)99));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
    }

    [Fact]
    public void BackgroundOptInSurvivesReopenAndInvalidatesTheReviewedOccurrence()
    {
        var clock = new FixtureClock();
        var service = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var task = new ScheduledTaskRecord("a", "Work", "Prompt", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000);
        service.Upsert(task);
        clock.Now += TimeSpan.FromMinutes(1);
        var due = Assert.Single(service.PreviewDueForClaim());
        var baseline = service.CaptureLocalDefinitionEdit(task.TaskId)!;
        var peer = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        Assert.False(baseline.Definition.AllowBackground);
        Assert.True(peer.IsCurrentPreviewedDue(due));
        Assert.Equal(due.DueAt, peer.GetNextDueAt(task.TaskId));
        Assert.Equal(ScheduledDefinitionEditStatus.Updated, peer.TryApplyLocalDefinitionEdit(baseline, task with { AllowBackground = true }));
        Assert.False(service.IsCurrentLocalDefinition(baseline));
        Assert.False(service.IsCurrentPreviewedDue(due));
        Assert.Null(service.TryClaimPreviewedDue(due));
        var reopened = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        Assert.True(Assert.Single(reopened.List()).AllowBackground);
        Assert.Equal(due.DueAt, Assert.Single(reopened.PreviewDueForClaim()).DueAt);
    }

    [Fact]
    public void LegacyMigrationDefaultsOffWithoutResettingPreviouslyClaimedSlot()
    {
        var clock = new FixtureClock();
        var store = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var task = new ScheduledTaskRecord("a", "Work", "Prompt", ScheduleTriggerKind.Interval, true, IntervalMs: 60_000);
        store.Upsert(task);
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.NotNull(store.TryClaimDue(task.TaskId));
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE local_scheduled_tasks DROP COLUMN allow_background;";
            command.ExecuteNonQuery();
        }
        var migrated = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        Assert.False(Assert.Single(migrated.List()).AllowBackground);
        Assert.Null(migrated.TryClaimDue(task.TaskId));
        Assert.Equal(clock.Now.AddMinutes(1), migrated.GetNextDueAt(task.TaskId));
    }

    [Fact]
    public void ExistingMacOptInDoesNotMigrateIntoLinuxOrResetClaimedOutcome()
    {
        var clock = new FixtureClock();
        var store = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var task = new ScheduledTaskRecord("a", "Work", "Prompt", ScheduleTriggerKind.Interval, true,
            IntervalMs: 60_000, AllowBackground: true);
        store.Upsert(task);
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.NotNull(store.TryClaimDue(task.TaskId));

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE local_scheduled_tasks DROP COLUMN allow_linux_background;";
            command.ExecuteNonQuery();
        }
        var migrated = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        var record = Assert.Single(migrated.List());
        Assert.True(record.AllowBackground);
        Assert.False(record.AllowLinuxBackground);
        Assert.Null(migrated.TryClaimDue(task.TaskId));
        clock.Now += TimeSpan.FromMinutes(1);
        var due = Assert.Single(migrated.PreviewDueForClaim());
        var edit = migrated.CaptureLocalDefinitionEdit(task.TaskId)!;
        Assert.Equal(ScheduledDefinitionEditStatus.Updated,
            migrated.TryApplyLocalDefinitionEdit(edit, record with { AllowLinuxBackground = true }));
        Assert.Null(migrated.TryClaimPreviewedDue(due));
        var reopened = ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, clock);
        Assert.Equal(due.DueAt, reopened.GetNextDueAt(task.TaskId));
        Assert.True(Assert.Single(reopened.List()).AllowLinuxBackground);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddHours(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
