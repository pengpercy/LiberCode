using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadGoalTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");

    [Fact]
    public void RecommendedGoalDraftRejectsStaleGoalAndOccupiedDraftAtomically()
    {
        using var fixture = new GoalDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        using var external = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("a", "A", "Objective", Selection).ThreadId;
        store.SetThreadGoal(id, null, "First goal");
        var stale = store.ReadThreadGoal(id)!;
        external.SetThreadGoal(id, stale.Revision, "Second goal");
        Assert.False(store.TryInsertGoalRecommendationDraft(id, stale.Revision!, "Draft for the first goal"));
        var fresh = store.ReadThreadGoal(id)!;
        external.WriteComposerDraft(id, "Existing draft");
        Assert.False(store.TryInsertGoalRecommendationDraft(id, fresh.Revision!, "Draft for the second goal"));
        Assert.Equal("Existing draft", store.ReadComposerDraft(id));
        Assert.Empty(store.GetThread(id)!.Turns);
        Assert.Empty(store.ReadComposerQueue());
    }

    [Fact]
    public void SavesAndReopensOnlyTheOriginalThreadWithoutSendingOrUpdatingActivity()
    {
        using var fixture = new GoalDatabase();
        ThreadRecord thread;
        string other;
        using (var store = new SqliteOrchestrationEngine(fixture.Path))
        {
            thread = store.CreateThread("a", "A", "Same title", Selection);
            other = store.CreateThread("a", "A", "Same title", Selection).ThreadId;
            Assert.Equal(new ThreadGoalSnapshot(null, null), store.ReadThreadGoal(thread.ThreadId));
            Assert.Equal(ThreadGoalChange.Applied,
                store.SetThreadGoal(thread.ThreadId, null, "  全部通过\r\n\tPreserve indentation 🧩  "));
        }

        using var reopened = new SqliteOrchestrationEngine(fixture.Path);
        var goal = reopened.ReadThreadGoal(thread.ThreadId)!;
        Assert.Equal("全部通过\r\n\tPreserve indentation 🧩", goal.Objective);
        Assert.NotNull(goal.Revision);
        Assert.Equal(new ThreadGoalSnapshot(null, null), reopened.ReadThreadGoal(other));
        var after = reopened.GetThread(thread.ThreadId)!;
        Assert.Equal(thread.Title, after.Title);
        Assert.Equal(thread.LastActivityAt, after.LastActivityAt);
        Assert.Empty(after.Turns);
        Assert.Empty(reopened.ReadComposerQueue());
        Assert.Equal(ThreadGoalChange.Unchanged, reopened.SetThreadGoal(thread.ThreadId, goal.Revision, goal.Objective));
        Assert.Equal(goal, reopened.ReadThreadGoal(thread.ThreadId));
    }

    [Fact]
    public void EmptyAndOldDialogsCannotRestoreOrClearAnotherWindowGoal()
    {
        using var fixture = new GoalDatabase();
        using var first = new SqliteOrchestrationEngine(fixture.Path);
        using var second = new SqliteOrchestrationEngine(fixture.Path);
        var id = first.CreateThread("a", "A", "Goal", Selection).ThreadId;
        var initiallyEmpty = second.ReadThreadGoal(id)!;
        Assert.Equal(ThreadGoalChange.Applied, first.SetThreadGoal(id, initiallyEmpty.Revision, "first"));
        var stale = second.ReadThreadGoal(id)!;
        Assert.Equal(ThreadGoalChange.Applied, first.SetThreadGoal(id, stale.Revision, "latest"));
        Assert.Equal(ThreadGoalChange.Conflict, second.SetThreadGoal(id, stale.Revision, null));
        var current = first.ReadThreadGoal(id)!;
        Assert.Equal("latest", current.Objective);
        Assert.Equal(ThreadGoalChange.InvalidObjective, first.SetThreadGoal(id, current.Revision, " "));
        Assert.Equal(ThreadGoalChange.Applied, first.SetThreadGoal(id, current.Revision, null));
        var cleared = first.ReadThreadGoal(id)!;
        Assert.Null(cleared.Objective);
        Assert.NotNull(cleared.Revision);
        Assert.Equal(ThreadGoalChange.Conflict, second.SetThreadGoal(id, initiallyEmpty.Revision, "stale"));
        Assert.Equal(ThreadGoalChange.Unchanged, second.SetThreadGoal(id, cleared.Revision, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingThreadOrProjectRemovesObjectiveAndEvenClearedRevision(bool project)
    {
        using var fixture = new GoalDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("a", "A", "Goal", Selection).ThreadId;
        var other = store.CreateThread("b", "B", "Other Goal", Selection).ThreadId;
        Assert.Equal(ThreadGoalChange.Applied, store.SetThreadGoal(id, null, "first"));
        Assert.Equal(ThreadGoalChange.Applied, store.SetThreadGoal(other, null, "keep"));
        var snapshot = store.ReadThreadGoal(id)!;
        Assert.Equal(ThreadGoalChange.Applied, store.SetThreadGoal(id, snapshot.Revision, null));
        var cleared = store.ReadThreadGoal(id)!;
        if (project) store.DeleteProject("a"); else store.DeleteThread(id);

        Assert.Null(store.ReadThreadGoal(id));
        Assert.Equal(ThreadGoalChange.ThreadUnavailable, store.SetThreadGoal(id, cleared.Revision, "stale"));
        Assert.Equal("keep", store.ReadThreadGoal(other)!.Objective);
        using var conn = new SqliteConnection($"Data Source={fixture.Path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM thread_goals;";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public void RejectsInvalidOrOversizedTextWithoutChangingSavedGoal()
    {
        using var fixture = new GoalDatabase();
        using var store = new SqliteOrchestrationEngine(fixture.Path);
        var id = store.CreateThread("a", "A", "Goal", Selection).ThreadId;
        var limit = new string('x', SqliteOrchestrationEngine.ThreadGoalMaxLength);
        Assert.Equal(ThreadGoalChange.Applied, store.SetThreadGoal(id, null, " " + limit + "\n"));
        var before = store.ReadThreadGoal(id)!;
        foreach (var value in new[] { "x\u0000y", "x\u000By", "\uD800", limit + "x" })
            Assert.Equal(ThreadGoalChange.InvalidObjective, store.SetThreadGoal(id, before.Revision, value));
        Assert.Equal(before, store.ReadThreadGoal(id));
        Assert.Equal(limit, before.Objective);
    }

    private sealed class GoalDatabase : IDisposable
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("libercode-thread-goals-").FullName;
        public string Path => System.IO.Path.Combine(_directory, "workspace.sqlite");
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_directory, recursive: true);
        }
    }
}
