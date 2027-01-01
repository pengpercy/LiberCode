using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native local-state subset of T3 threadCommands.test.ts:334–395.
    private static void LocalThreadCommands()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-local-thread-commands-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            var first = store.CreateThread("local", "Workspace", "First", Selection);
            var second = store.CreateThread("local", "Workspace", "Second", Selection);
            var third = store.CreateThread("local", "Workspace", "Third", Selection);
            var vm = new MainWindowViewModel(store);
            ThreadRecord Row(ThreadRecord reference) => vm.Threads.Single(thread => thread.ThreadId == reference.ThreadId);
            ThreadUiState State(ThreadRecord reference) => store.ReadThreadUiStates()[reference.ThreadId];
            var wake = DateTimeOffset.UtcNow.AddHours(1);

            Require(!ReferenceEquals(first, Row(first)) && first.ThreadId == Row(first).ThreadId &&
                first.ProjectId == Row(first).ProjectId && !vm.IsSnoozed(Row(first)) &&
                !store.ReadThreadUiStates().ContainsKey(first.ThreadId),
                "same local direct caller snapshot after native workspace load, no prior snooze state");
            Console.WriteLine("Native direct local Snooze compatibility preflight: same local owner, prior record from creation, independently loaded row, no prior snooze.");
            vm.Snooze(first, wake);
            Require(!vm.IsSnoozed(Row(first)) && !store.ReadThreadUiStates().ContainsKey(first.ThreadId),
                "obsolete creation record must not acquire a new snooze or a durable UI row");
            vm.Snooze(Row(first), wake);
            Require(vm.IsSnoozed(Row(first)) && State(first).SnoozedUntil == wake, "local snooze updates the row and committed wake");
            vm.Snooze(Row(first), DateTimeOffset.UtcNow.AddMinutes(-1));
            Require(State(first).SnoozedUntil == wake, "invalid past snooze cannot erase the existing wake");
            vm.Snooze(Row(first), null);
            Require(!vm.IsSnoozed(Row(first)) && State(first).SnoozedUntil is null, "local unsnooze removes the wake from row and DB");

            vm.SetPinned(first, true);
            vm.Snooze(Row(first), wake);
            vm.SetSettled(first, true);
            Require(Row(first) is { IsSettled: true, IsPinned: false } && !vm.IsSnoozed(Row(first)) &&
                State(first) is { IsSettled: true, IsPinned: false, SnoozedUntil: null, SettledAt: not null },
                "settling the live row clears both the pin and snooze atomically");
            vm.SetSettled(first, false);
            Require(!Row(first).IsSettled && State(first).SettledAt is null, "unsettling clears the persisted settlement timestamp");

            vm.SetSettled(first, true);
            vm.Snooze(Row(first), wake);
            vm.SetPinned(first, true);
            Require(Row(first) is { IsPinned: true, IsSettled: false } &&
                State(first) is { IsPinned: true, IsSettled: false, SettledAt: null, SnoozedUntil: null },
                "pinning promotes the latest settled/snoozed row, never restoring the stale command snapshot");
            vm.SetPinned(second, true);
            Require(vm.MoveThread(Row(first), Row(second), insertAfter: true) &&
                State(first).SortIndex > State(second).SortIndex, "local pinned reorder persists rank");
            vm.SetPinned(first, false);
            Require(!Row(first).IsPinned && !State(first).IsPinned, "unpin updates the visible row and durable state");
            Require(vm.MoveThread(Row(first), Row(third), insertAfter: true) &&
                State(first).SortIndex > State(third).SortIndex, "same-shelf active reorder persists rank");

            vm.SetAutoSettle(first, false);
            Require(!vm.AutoSettleEnabled(Row(first)) && !State(first).AutoSettleEnabled, "disabling local automatic settle persists immediately");

            using (var fixture = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
            {
                fixture.Open();
                using var command = fixture.CreateCommand();
                command.CommandText = "CREATE TRIGGER reject_fixture_lifecycle BEFORE UPDATE ON thread_ui_state BEGIN SELECT RAISE(ABORT, 'fixture'); END;";
                command.ExecuteNonQuery();
                vm.SetPinned(first, true);
                vm.SetSettled(first, true);
                vm.Snooze(Row(first), wake);
                vm.SetAutoSettle(Row(first), true);
                Require(Row(first) is { IsPinned: false, IsSettled: false } && !vm.IsSnoozed(Row(first)) && !vm.AutoSettleEnabled(Row(first)) &&
                    State(first) is { IsPinned: false, IsSettled: false, SnoozedUntil: null, AutoSettleEnabled: false },
                    "a rejected app-owned SQLite write leaves visible and durable placement unchanged");
                command.CommandText = "DROP TRIGGER reject_fixture_lifecycle;";
                command.ExecuteNonQuery();
            }

            vm.Snooze(Row(first), wake);
            vm.SetSettled(second, true);
            using var reopened = new SqliteOrchestrationEngine(database);
            var afterRestart = reopened.ReadThreadUiStates();
            Require(afterRestart[first.ThreadId].SnoozedUntil == wake && !afterRestart[first.ThreadId].AutoSettleEnabled &&
                afterRestart[second.ThreadId].IsSettled,
                "local effects survive reopening the database without any remote outbox, replay, or provider dispatch");
        }
        finally { folder.Delete(recursive: true); }
    }
}
