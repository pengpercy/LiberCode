using LiberCode.Core.Automation;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledWorkspaceDefinitionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"libercode-schedule-workspace-{Guid.NewGuid():N}");
    private string Database => Path.Combine(_folder, "schedules.sqlite");
    private readonly FixtureClock _clock = new();
    private ScheduledTaskService Open() => ScheduledTaskService.OpenLocal(Database, TimeZoneInfo.Utc, _clock);
    private static ScheduledTaskRecord TaskRecord => new("a", "Work", "Prompt", ScheduleTriggerKind.Interval, true,
        IntervalMs: 60_000, ProjectId: "fixture-project");

    [Theory]
    [InlineData("worktree", "origin/feature", null)]
    [InlineData("checkout", null, "/home/other/Fixture Checkout")]
    [InlineData("checkout", null, @"C:\Projects\Fixture Checkout")]
    [InlineData("project", null, null)]
    public void PersistsWorkspaceDefinitionAcrossFiniteClaimAndReopen(string mode, string? branch, string? path)
    {
        var task = TaskRecord with { EnvironmentHost = "fixture-host:22", WorkspaceMode = mode,
            WorkspaceBaseBranch = branch, WorkspaceCheckout = path };
        var writer = Open();
        writer.Upsert(task);
        _clock.Now += TimeSpan.FromMinutes(1);
        var reopened = Open();
        var expected = Assert.Single(reopened.PreviewDueForClaim());
        Assert.NotNull(writer.TryClaimPreviewedDue(expected));
        Assert.Equal(task, Assert.Single(Open().List()));
        Assert.Null(Open().TryClaimPreviewedDue(expected));
    }

    [Theory]
    [InlineData("unknown", null, null)]
    [InlineData("project", "main", null)]
    [InlineData(null, null, "/orphaned/checkout")]
    [InlineData("worktree", null, null)]
    [InlineData("worktree", "-bad", null)]
    [InlineData("worktree", "feature/../main", null)]
    [InlineData("worktree", "refs/heads/name.lock", null)]
    [InlineData("worktree", "main", "/wrong/option")]
    [InlineData("checkout", null, null)]
    [InlineData("checkout", null, "./checkout")]
    [InlineData("checkout", null, "/project/../escape")]
    [InlineData("checkout", null, "ssh://login@host/checkout")]
    [InlineData("checkout", null, @"\\server\share")]
    [InlineData("checkout", null, @"C:\Projects\..\escape")]
    public void RejectsInvalidShapeWithoutWriting(string? mode, string? branch, string? checkout)
    {
        var store = Open();
        store.Upsert(TaskRecord);
        var before = store.CaptureLocalDefinitionEdit(TaskRecord.TaskId)!;
        var invalid = TaskRecord with { WorkspaceMode = mode, WorkspaceBaseBranch = branch, WorkspaceCheckout = checkout };
        Assert.Equal(ScheduledDefinitionStatus.Invalid, store.PreviewDefinition(invalid).Status);
        Assert.Throws<ArgumentException>(() => store.Upsert(invalid));
        Assert.Equal(ScheduledDefinitionEditStatus.Invalid, store.TryApplyLocalDefinitionEdit(before, invalid));
        Assert.Equal(TaskRecord, Assert.Single(Open().List()));
    }

    [Fact]
    public void RejectsDestinationOverridesAndUnregisteredCredentialShape()
    {
        var store = Open();
        var worktree = TaskRecord with { WorkspaceMode = "worktree", WorkspaceBaseBranch = "main" };
        var checkout = TaskRecord with { WorkspaceMode = "checkout", WorkspaceCheckout = "/fixture/checkout" };
        Assert.Throws<ArgumentException>(() => store.Upsert(worktree with { DestinationThreadId = "thread" }));
        Assert.Throws<ArgumentException>(() => store.Upsert(checkout with { DestinationThreadId = "thread" }));
        Assert.Throws<ArgumentException>(() => store.Upsert(worktree with { ProjectId = null }));
        Assert.Throws<ArgumentException>(() => store.Upsert(TaskRecord with { EnvironmentHost = "host", ProjectId = null }));
        Assert.Throws<ArgumentException>(() => store.Upsert(TaskRecord with { EnvironmentHost = "ssh://u:secret@host" }));
        Assert.Empty(store.List());
    }

    [Fact]
    public void WorkspaceOnlyChangesInvalidateReviewedDefinitionAndOccurrenceWithoutRescheduling()
    {
        var store = Open();
        var one = TaskRecord with { WorkspaceMode = "worktree", WorkspaceBaseBranch = "main" };
        store.Upsert(one);
        _clock.Now += TimeSpan.FromMinutes(1);
        var oldEdit = store.CaptureLocalDefinitionEdit(one.TaskId)!;
        var oldDue = Assert.Single(store.PreviewDueForClaim());
        Assert.True(Open().IsCurrentLocalDefinition(oldEdit));
        Assert.False(new ScheduledTaskService(_clock, TimeZoneInfo.Utc).IsCurrentLocalDefinition(oldEdit));
        var two = one with { WorkspaceBaseBranch = "next" };
        Assert.Equal(ScheduledDefinitionEditStatus.Updated, Open().TryApplyLocalDefinitionEdit(oldEdit, two));
        Assert.False(store.IsCurrentLocalDefinition(oldEdit));
        Assert.Equal(ScheduledDefinitionEditStatus.Stale, store.TryApplyLocalDefinitionEdit(oldEdit, one));
        Assert.Null(store.TryClaimPreviewedDue(oldDue));
        var newDue = Assert.Single(store.PreviewDueForClaim());
        Assert.Equal(oldDue.DueAt, newDue.DueAt);
        Assert.NotNull(store.TryClaimPreviewedDue(newDue));
    }

    [Fact]
    public void MigrationAddsNullableWorkspaceColumnsWithoutChangingAnExistingClaim()
    {
        var store = Open();
        store.Upsert(TaskRecord);
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.NotNull(store.TryClaimDue(TaskRecord.TaskId));
        var next = store.GetNextDueAt(TaskRecord.TaskId);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                ALTER TABLE local_scheduled_tasks DROP COLUMN environment_host;
                ALTER TABLE local_scheduled_tasks DROP COLUMN workspace_mode;
                ALTER TABLE local_scheduled_tasks DROP COLUMN workspace_base_branch;
                ALTER TABLE local_scheduled_tasks DROP COLUMN workspace_checkout;
                """;
            command.ExecuteNonQuery();
        }
        var reopened = Open();
        Assert.Equal(TaskRecord, Assert.Single(reopened.List()));
        Assert.Equal(next, reopened.GetNextDueAt(TaskRecord.TaskId));
        Assert.Null(reopened.TryClaimDue(TaskRecord.TaskId));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddHours(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
