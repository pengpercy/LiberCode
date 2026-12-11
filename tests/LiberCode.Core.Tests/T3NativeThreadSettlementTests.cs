using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;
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
    public void UnreadableSettlementTimeDoesNotHideSettledOrHealthySidebarRows()
    {
        var root = Directory.CreateTempSubdirectory("libercode-settlement-legacy-value-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var damaged = store.CreateThread("p", "Fixture", "Damaged metadata", Selection).ThreadId;
            var healthy = store.CreateThread("p", "Fixture", "Valid metadata", Selection).ThreadId;
            var settled = new ThreadUiState(true, true, false, null, false, 7, "fixture", null) { SettledAt = Now };
            var healthyState = settled with { IsPinned = false, SortIndex = 3, SettledAt = Now.AddHours(-1) };
            store.WriteThreadUiStates([new(damaged, settled), new(healthy, healthyState)]);

            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            raw.Open();
            using var sql = raw.CreateCommand();
            const string oldValue = "unreadable legacy timestamp";
            sql.CommandText = "UPDATE thread_ui_state SET settled_at = $value WHERE thread_id = $thread;";
            sql.Parameters.AddWithValue("$value", oldValue);
            var id = sql.Parameters.AddWithValue("$thread", damaged);
            Assert.Equal(1, sql.ExecuteNonQuery());
            sql.Parameters.RemoveAt("$value");
            sql.CommandText = "SELECT settled_at FROM thread_ui_state WHERE thread_id = $thread;";
            id.Value = healthy;
            var healthyRaw = Assert.IsType<string>(sql.ExecuteScalar());

            using var reopened = new SqliteOrchestrationEngine(path);
            var restored = reopened.ReadThreadUiStates();
            Assert.Equal(settled with { SettledAt = null }, restored[damaged]);
            Assert.Equal(healthyState, restored[healthy]);
            Assert.Equal(healthyRaw, sql.ExecuteScalar());
            id.Value = damaged;
            Assert.Equal(oldValue, sql.ExecuteScalar());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ActiveThreadCannotRecoverOrPersistAStaleSettlementTimestamp()
    {
        var root = Directory.CreateTempSubdirectory("libercode-settlement-timestamps-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var active = store.CreateThread("p", "Fixture", "Active", Selection).ThreadId;
            var settled = store.CreateThread("p", "Fixture", "Settled", Selection).ThreadId;
            var archived = store.CreateThread("p", "Fixture", "Archived", Selection).ThreadId;
            var ordered = store.CreateThread("p", "Fixture", "Apply order", Selection).ThreadId;
            var activeState = new ThreadUiState(true, false, false, Now.AddDays(1), true, 3, "fixture", null);
            var old = Now.AddDays(-30);
            store.WriteThreadUiStates([
                new(active, activeState),
                new(settled, activeState with { IsSettled = true, SettledAt = old }),
                new(archived, activeState with { IsArchived = true, SettledAt = old })
            ]);

            using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            raw.Open();
            using var statement = raw.CreateCommand();
            statement.CommandText = "UPDATE thread_ui_state SET settled_at = $old WHERE thread_id = $id;";
            statement.Parameters.AddWithValue("$old", old.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            var idParameter = statement.Parameters.AddWithValue("$id", active);
            Assert.Equal(1, statement.ExecuteNonQuery());
            var before = store.GetThread(active);
            var events = store.GetEvents(active).ToArray();

            using var reopened = new SqliteOrchestrationEngine(path);
            var restored = reopened.ReadThreadUiStates();
            Assert.Equal(activeState, restored[active]);
            Assert.Equal(old, restored[settled].SettledAt);
            Assert.Equal(old, restored[archived].SettledAt);

            // Recovery is read-only, and does not rewrite the old row or transcript.
            statement.CommandText = "SELECT settled_at FROM thread_ui_state WHERE thread_id = $id;";
            statement.Parameters.RemoveAt("$old");
            Assert.Equal(old.ToString("O", System.Globalization.CultureInfo.InvariantCulture), statement.ExecuteScalar());
            Assert.Equal(before?.LastActivityAt, reopened.GetThread(active)?.LastActivityAt);
            Assert.Equal(events, reopened.GetEvents(active).ToArray());

            // Neither a concurrent/sidebar-order insertion nor a normal preference
            // save can assign that obsolete timestamp to an active conversation.
            reopened.WriteThreadOrder([new(ordered, activeState with { SettledAt = old })]);
            idParameter.Value = ordered;
            Assert.Equal(DBNull.Value, statement.ExecuteScalar());
            reopened.WriteThreadUiStates([new(active, activeState with { SettledAt = old })]);
            idParameter.Value = active;
            Assert.Equal(DBNull.Value, statement.ExecuteScalar());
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
