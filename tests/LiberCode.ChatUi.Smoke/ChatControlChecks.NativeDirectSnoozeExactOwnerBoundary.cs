using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Exact direct positive/refusal boundary. An older snapshot is never a
    // fresh snooze observation, even for the same local identity with policy
    // enabled. This is deliberately NOT the withdrawn stale-owner wrapper.
    internal static void NativeDirectSnoozeExactOwnerBoundary()
    {
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "direct-snooze-exact.db");
        {
            using var store = new SqliteOrchestrationEngine(path);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var old = store.CreateThread("local", "Legacy local", "OFF legacy direct owner", Selection);
            var vm = new MainWindowViewModel(store);
            vm.Settings.StopProviderBackgroundRefresh();
            try
            {
                var current = vm.Threads.Single(thread => thread.ThreadId == old.ThreadId);
                Require(!ReferenceEquals(old, current) && current.ThreadId == old.ThreadId &&
                    current.ProjectId == old.ProjectId && peer.ReadSetting(AutoSettlePolicy.SettingKey) is null &&
                    !peer.ReadThreadUiStates().ContainsKey(old.ThreadId) && !vm.IsSnoozed(current),
                    "exact OFF legacy distinct same-identity creation and loaded records; genuinely absent sidebar state");
                var deadline = DateTimeOffset.UtcNow.AddHours(1);
                foreach (var stale in new[]
                {
                    old, old with { ProjectId = "different-project" },
                    old with { DeviceLabel = "fixture-other-device-" + Guid.NewGuid().ToString("N") }
                })
                {
                    vm.Snooze(stale, deadline);
                    Require(!peer.ReadThreadUiStates().ContainsKey(old.ThreadId) &&
                        !vm.IsSnoozed(current) && peer.ReadSetting(AutoSettlePolicy.SettingKey) is null,
                        "OFF stale/foreign creation snapshots may not acquire new Snooze state");
                }
                vm.Snooze(current, deadline);
                var persisted = peer.ReadThreadUiStates()[old.ThreadId];
                Require(persisted.SnoozedUntil is { } actual && actual.EqualsExact(deadline) &&
                    vm.IsSnoozed(current) && peer.ReadSetting(AutoSettlePolicy.SettingKey) is null,
                    "fresh exact legacy local caller remains ordinary OFF positive");
                vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == old.ThreadId), null);
                Require(peer.ReadThreadUiStates()[old.ThreadId] == (persisted with { SnoozedUntil = null }) &&
                    !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == old.ThreadId)) &&
                    peer.ReadSetting(AutoSettlePolicy.SettingKey) is null,
                    "fresh exact legacy clear remains available without enrolling policy");
            }
            finally
            {
                vm.StopLocalAutoSettle();
                vm.StopLocalScheduledTasks();
                vm.CloseOrchestration();
            }
        }
        {
            // A new independent database and explicit enrollment. Same-owner
            // stale caller must fail even when a current owner could establish
            // a trusted pending generation on the very next actual action.
            var enabledPath = Path.Combine(directory.Root.FullName, "direct-snooze-enabled.db");
            var project = Guid.NewGuid().ToString("N");
            using var store = new SqliteOrchestrationEngine(enabledPath);
            Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
                "isolated registered local owner");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            Require(AutoSettlePolicy.TryRead(null, out var off) &&
                AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow.AddDays(-2), off, out var on) &&
                store.TryWriteAutoSettlePolicy(null, on.Serialize()!), "explicit local ON enrollment");
            var policy = store.ReadSetting(AutoSettlePolicy.SettingKey);
            var seed = store.CreateThread(project, "Fixture", "ON exact direct owner", Selection);
            store.AppendTurn(seed.ThreadId, "Inert prompt.", "Inert answer.", Selection);
            // Fresh durable completed record from before constructing VM,
            // but not the VM's actual reference-exact loaded owner.
            var old = store.GetThread(seed.ThreadId)!;
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(enabledPath);
            var vm = new MainWindowViewModel(store);
            vm.Settings.StopProviderBackgroundRefresh();
            using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = enabledPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            audit.Open();
            try
            {
                var current = vm.Threads.Single(thread => thread.ThreadId == old.ThreadId);
                var d1 = DateTimeOffset.UtcNow.AddHours(1);
                var d2 = d1.AddHours(1);
                Require(!ReferenceEquals(old, current) && old.ProjectId == current.ProjectId &&
                    !peer.ReadThreadUiStates().ContainsKey(old.ThreadId) && Receipt() is null,
                    "ON distinct same-owner snapshots begin absent, with no trusted snooze receipt");
                vm.Snooze(old, d1);
                Require(!peer.ReadThreadUiStates().ContainsKey(old.ThreadId) && Receipt() is null &&
                    !vm.IsSnoozed(current) && peer.ReadSetting(AutoSettlePolicy.SettingKey) == policy,
                    "ON old same owner may not establish pending trusted generation");
                vm.Snooze(current, d1);
                var first = Receipt();
                var firstState = peer.ReadThreadUiStates()[old.ThreadId];
                Require(first is { State: 0, Wake: null } initial &&
                    initial.Deadline == d1.ToString("O", CultureInfo.InvariantCulture) &&
                    Guid.TryParseExact(initial.Generation, "N", out _) &&
                    firstState.SnoozedUntil == d1 && vm.IsSnoozed(current) &&
                    peer.ReadAutoSettleSnoozeWitness(peer.GetThread(old.ThreadId)!, firstState) is not null,
                    "fresh exact ON direct positive creates actual pending generation");
                foreach (var stale in new[]
                {
                    old, old with { ProjectId = "different-project" },
                    old with { DeviceLabel = "fixture-other-device-" + Guid.NewGuid().ToString("N") },
                    old with { LocalSideChatParentId = "fixture-other-parent" },
                    old with { IsBorrowedWorktree = true }
                })
                {
                    vm.Snooze(stale, d2);
                    Require(peer.ReadThreadUiStates()[old.ThreadId] == firstState && Receipt() == first &&
                        vm.IsSnoozed(current) && peer.ReadSetting(AutoSettlePolicy.SettingKey) == policy,
                        "stale/foreign caller may not replace exact current pending observation");
                }
                vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == old.ThreadId), d2);
                var renewed = Receipt();
                Require(renewed is { State: 0, Wake: null } changed &&
                    changed.Deadline == d2.ToString("O", CultureInfo.InvariantCulture) &&
                    changed.Generation != first!.Value.Generation &&
                    peer.ReadThreadUiStates()[old.ThreadId].SnoozedUntil == d2,
                    "fresh exact current resnooze alone establishes next generation");
                Require(peer.GetThread(old.ThreadId)?.Turns.Single().AssistantMarkdown == "Inert answer." &&
                    peer.ReadComposerQueue().Count == 0 && peer.ReadSetting(AutoSettlePolicy.SettingKey) == policy,
                    "explicit ON exact direct boundaries preserve transcript, queue and policy");
                Console.WriteLine("Native direct Snooze exact owner boundary accepted: OFF and ON old snapshots refused, fresh exact owners work, stale/foreign ON cannot establish or replace trusted snooze generations.");

                (int State, string Generation, string? Deadline, string? Wake)? Receipt()
                {
                    using var command = audit.CreateCommand();
                    command.CommandText = "SELECT state,generation,pending_deadline,last_wake_utc FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;";
                    command.Parameters.AddWithValue("$id", old.ThreadId);
                    using var row = command.ExecuteReader();
                    return row.Read() ? (row.GetInt32(0), row.GetString(1), row.IsDBNull(2) ? null : row.GetString(2),
                        row.IsDBNull(3) ? null : row.GetString(3)) : null;
                }
            }
            finally
            {
                vm.StopLocalAutoSettle();
                vm.StopLocalScheduledTasks();
                vm.CloseOrchestration();
            }
        }
    }
}
