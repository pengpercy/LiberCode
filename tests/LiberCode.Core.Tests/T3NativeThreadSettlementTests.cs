using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeThreadSettlementTests
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "model", "");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PersistingSettledSidebarStateDoesNotRewriteActivityOrTranscriptAcrossReorder()
    {
        var root = Directory.CreateTempSubdirectory("libercode-settled-activity-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var id = store.CreateThread("p", "Fixture", "Current", Selection).ThreadId;
            var turn = store.AppendTurn(id, "fixture prompt", "fixture answer", Selection);
            var activity = store.GetThread(id)!.LastActivityAt;
            Assert.NotNull(activity);
            var events = store.GetEvents(id).ToArray();
            var prior = new ThreadUiState(false, false, false, Now, true, 7, null, null);
            var settled = prior with { IsSettled = true, SnoozedUntil = null, SettledAt = Now };
            store.WriteThreadUiStates([new(id, settled)]);

            // A separate sidebar with an older state changes only the row rank.
            using (var other = new SqliteOrchestrationEngine(path))
                other.WriteThreadOrder([new(id, prior with { SortIndex = 3 })]);

            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Equal(settled with { SortIndex = 3 }, reopened.ReadThreadUiStates()[id]);
            var stored = reopened.GetThread(id)!;
            Assert.Equal(activity, stored.LastActivityAt);
            Assert.Equal(ThreadStatus.Completed, stored.Status);
            Assert.Equal(turn.TurnId, Assert.Single(stored.Turns).TurnId);
            Assert.Equal(events, reopened.GetEvents(id).ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CompletingSnoozedTurnKeepsParkedDeadlineUntilTimerAndDoesNotCreateNewActivityOnWake()
    {
        var root = Directory.CreateTempSubdirectory("libercode-settled-snooze-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var id = store.CreateThread("p", "Fixture", "Snoozed", Selection).ThreadId;
            var deadline = Now.AddHours(1);
            var parked = new ThreadUiState(false, false, false, deadline, true, null, null, null);
            store.WriteThreadUiStates([new(id, parked)]);
            store.AppendTurn(id, "fixture prompt", "fixture answer", Selection);
            using var reopened = new SqliteOrchestrationEngine(path);

            var completed = reopened.GetThread(id)!;
            Assert.Equal(ThreadStatus.Completed, completed.Status);
            Assert.Equal(LocalThreadActivityPhase.Inactive,
                LocalThreadActivity.Resolve(completed.Status, false, false, false, false));
            Assert.Equal(parked, reopened.ReadThreadUiStates()[id]);
            var events = reopened.GetEvents(id).ToArray();
            Assert.Equal(0, reopened.ExpireThreadSnoozes(deadline.AddTicks(-1)));
            Assert.Equal(1, reopened.ExpireThreadSnoozes(deadline));
            Assert.Equal(parked with { SnoozedUntil = null }, store.ReadThreadUiStates()[id]);
            Assert.Equal(completed.LastActivityAt, store.GetThread(id)!.LastActivityAt);
            Assert.Equal(events, store.GetEvents(id).ToArray());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CompletedChildKeepsIndependentNativeStatusWithoutChangingPinnedParentsActivity()
    {
        var root = Directory.CreateTempSubdirectory("libercode-settled-child-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var parent = store.CreateThread("p", "Fixture", "Parent", Selection);
            var child = store.CreateThread("p", "Fixture", "Child", Selection);
            var parentUi = new ThreadUiState(true, false, false, null, true, null, null, null);
            store.WriteThreadUiStates([new(parent.ThreadId, parentUi)]);
            var task = new DelegatedTaskRecord("task:fixture", parent.ThreadId, child.ThreadId, "Local task",
                Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, Now.AddSeconds(-1), Now);
            store.WriteDelegatedTask(task);

            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Equal(task, Assert.Single(reopened.ReadDelegatedTasks()));
            Assert.Equal(parentUi, reopened.ReadThreadUiStates()[parent.ThreadId]);
            Assert.Equal(parent.LastActivityAt, reopened.GetThread(parent.ThreadId)!.LastActivityAt);
            var completedChild = reopened.GetThread(child.ThreadId)!;
            Assert.Equal(ThreadStatus.Completed, completedChild.Status);
            Assert.Equal(LocalThreadActivityPhase.Inactive,
                LocalThreadActivity.Resolve(completedChild.Status, false, false, false, false));
        }
        finally { root.Delete(recursive: true); }
    }
}
