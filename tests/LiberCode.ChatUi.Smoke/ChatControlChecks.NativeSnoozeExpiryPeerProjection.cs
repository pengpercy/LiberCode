using System.Diagnostics;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Supplementary mounted native :313 protection. An observed D1 may go due
    // after another local connection independently replaced it with D2. The
    // existing durable prune/retry must not clear D2, and the same mounted
    // desktop must restore the exact still-future snoozed projection.
    internal static void NativeSnoozeExpiryPeerProjection() => NativeSnoozeExpiryPeerProjectionCore(false);
    internal static void NativeSnoozeExpiryPeerProjectionBusy() => NativeSnoozeExpiryPeerProjectionCore(true);
    internal static void NativeSnoozeExpiryPeerProjectionPolicyGuard() => NativeSnoozeExpiryPeerProjectionCore(false, policyRevision: true);

    private static void NativeSnoozeExpiryPeerProjectionCore(bool busy, bool policyRevision = false)
    {
        const string draft = "Keep the unrelated foreground draft.";
        using var directory = new TempInspectorFindDirectory();
        var database = Path.Combine(directory.Root.FullName, "expiry-peer-projection.db");
        using var store = new SqliteOrchestrationEngine(database);
        var project = Guid.NewGuid().ToString("N");
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _), "register isolated local project");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled &&
            AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out var policy) &&
            store.TryWriteAutoSettlePolicy(null, policy.Serialize()!), "explicitly enroll synthetic one-day policy");
        var policyRaw = store.ReadSetting(AutoSettlePolicy.SettingKey);
        var originalEpoch = store.ReadSetting("desktop.sidebar.auto-settle-snooze-capture.v2");
        var target = store.CreateThread(project, "Fixture", "Peer deadline owner", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var mismatch = store.CreateThread(project, "Fixture", "Peer other metadata owner", Selection);
        store.AppendTurn(mismatch.ThreadId, "Separate prompt.", "Separate answer.", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Unrelated foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var normal = new ThreadUiState(false, false, false, null, true, 17, null, null);
        var mismatchNormal = normal with { SortIndex = 19, Branch = "original branch" };
        var foregroundState = normal with { SortIndex = 18 };
        store.WriteThreadUiStates([new(target.ThreadId, normal), new(mismatch.ThreadId, mismatchNormal),
            new(foreground.ThreadId, foregroundState)]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        audit.Open();
        using (var setup = audit.CreateCommand())
        {
            setup.CommandText = """
                CREATE TABLE fixture_expiry_peer_updates(thread_id TEXT NOT NULL);
                CREATE TABLE fixture_expiry_peer_clears(thread_id TEXT NOT NULL, old_deadline TEXT NOT NULL);
                CREATE TRIGGER fixture_expiry_peer_update AFTER UPDATE ON thread_ui_state
                    BEGIN INSERT INTO fixture_expiry_peer_updates VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_expiry_peer_clear AFTER UPDATE OF snoozed_until ON thread_ui_state
                    WHEN OLD.snoozed_until IS NOT NULL AND NEW.snoozed_until IS NULL
                    BEGIN INSERT INTO fixture_expiry_peer_clears VALUES(NEW.thread_id,OLD.snoozed_until); END;
                """;
            setup.ExecuteNonQuery();
        }
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId) };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        using var trace = new NativeExpiryBusyTrace();
        Trace.Listeners.Add(trace);
        try
        {
            window.Show(); window.Activate();
            Require(PumpUntil(() => window.IsActive && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == draft && vm.Providers.Count == 0, TimeSpan.FromSeconds(5)),
                "actual mounted desktop and unrelated draft ready");
            var d1 = DateTimeOffset.UtcNow.AddSeconds(8);
            vm.Snooze(Owner(target.ThreadId), d1);
            vm.Snooze(Owner(mismatch.ThreadId), d1);
            Require(PumpUntil(() => State(target.ThreadId) == (normal with { SnoozedUntil = d1 }) &&
                State(mismatch.ThreadId) == (mismatchNormal with { SnoozedUntil = d1 }) &&
                vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                vm.SnoozedThreads.Any(row => row.Thread.ThreadId == mismatch.ThreadId), TimeSpan.FromSeconds(2)),
                "both actual direct ordinary snoozes persist the D1 deadline");
            var header = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            var shelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            ExpandShelf();
            Require(PumpUntil(() => Row(target.ThreadId)?.DataContext is ThreadRow targetRow &&
                targetRow.SnoozeWakeClaim is { Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } } &&
                Row(mismatch.ThreadId)?.DataContext is ThreadRow mismatchRow &&
                mismatchRow.SnoozeWakeClaim is { Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } },
                TimeSpan.FromSeconds(2)), "both physical mounted shelf owners have exact tracked D1 claims");
            var original = (ThreadRow)Row(target.ThreadId)!.DataContext!;
            var originalReceipt = Receipt(target.ThreadId);
            Require(original.SnoozedUntil == d1 && original.SnoozeWakeClaim?.Deadline.EqualsExact(d1) == true &&
                originalReceipt.State == 0 && originalReceipt.Deadline == Stamp(d1) && originalReceipt.Wake is null &&
                Clears(target.ThreadId) == 0 && DateTimeOffset.UtcNow < d1,
                "exact original physical D1 and durable pending generation captured");

            if (busy)
            {
                // Real writer lock held across native D1 expiry. No fake timer
                // callback, no reflection, no test-only product mutation.
                var warnings = trace.Count;
                using (var blocker = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
                {
                    blocker.DefaultTimeout = 1; blocker.Open();
                    using var reservation = blocker.BeginTransaction(deferred: false);
                    Require(PumpUntil(() => trace.Count > warnings && Row(target.ThreadId) is null &&
                        !vm.IsSnoozed(Owner(target.ThreadId)) && !vm.IsSnoozed(Owner(mismatch.ThreadId)),
                        TimeSpan.FromSeconds(12)), "actual D1 timer removes presentation while real SQLite writer prevents clear");
                    Require(trace.Count == warnings + 1 && Receipt(target.ThreadId) == originalReceipt &&
                        Clears(target.ThreadId) == 0 && Clears(mismatch.ThreadId) == 0 &&
                        State(target.ThreadId).SnoozedUntil == d1,
                        "D1 durable receipt retained under actual busy warning");
                    reservation.Rollback();
                }
                // No dispatcher pump between writer release and peer update.
            }

            // Replace the exact persisted generation, not the local view. D2
            // remains future for the actual D1 prune/retry and another real timer.
            var peerNow = DateTimeOffset.UtcNow;
            var expectedPolicyRaw = policyRaw;
            if (policyRevision)
            {
                // A real explicit local preference change preserves enrollment
                // and capture epoch but rotates the exact policy revision.
                // Old D1 observation is not authority across that change.
                Require(AutoSettlePolicy.TryRead(policyRaw, out var before) && before.Enabled && before.Days == 1 &&
                    AutoSettlePolicy.TryCreate(2, peerNow, before, out var revised) && revised.Enabled &&
                    revised.Revision != before.Revision && revised.EnrolledAtUtc == before.EnrolledAtUtc &&
                    peer.TryWriteAutoSettlePolicy(policyRaw, revised.Serialize()!),
                    "actual peer explicitly changes day threshold and rotates policy revision");
                expectedPolicyRaw = peer.ReadSetting(AutoSettlePolicy.SettingKey);
                Require(expectedPolicyRaw is not null && expectedPolicyRaw != policyRaw && originalEpoch is not null &&
                    peer.ReadSetting("desktop.sidebar.auto-settle-snooze-capture.v2") == originalEpoch,
                    "peer threshold revision changed raw policy but preserves exact enrollment epoch");
            }
            var d2 = (peerNow > d1 ? peerNow : d1).AddSeconds(policyRevision ? 30 : 10);
            var replacement = peer.TryWriteObservedAutoSettleSnooze(peer.GetThread(target.ThreadId)!,
                State(target.ThreadId), d2, peerNow);
            var renewed = Receipt(target.ThreadId);
            var expectedD2 = normal with { SnoozedUntil = d2 };
            Require(replacement.Kind == AutoSettleSnoozeObservationKind.Tracked &&
                replacement.State == expectedD2 && replacement.Witness is not null &&
                renewed.State == 0 && renewed.Generation != originalReceipt.Generation &&
                renewed.Deadline == Stamp(d2) && renewed.Wake is null && Clears(target.ThreadId) == 0,
                "actual independent peer D2 creates a fresh tracked generation without clearing D1");
            var d3 = d2.AddMinutes(2);
            var peerMismatch = mismatchNormal with { SnoozedUntil = d3, SortIndex = 90, Branch = "peer branch" };
            peer.WriteThreadUiStates([new(mismatch.ThreadId, peerMismatch)]);
            Require(State(mismatch.ThreadId) == peerMismatch && Clears(mismatch.ThreadId) == 0,
                "independent peer changed other UI state as well as future deadline; must not be adopted");
            var targetWrites = Updates(target.ThreadId);
            var mismatchWrites = Updates(mismatch.ThreadId);

            // Invisible elapsed sentinel proves a real completed durable prune,
            // not just passage of wall clock or absence of an old row.
            var sentinel = peer.CreateThread(project, "Fixture", "Previously invisible elapsed sentinel", Selection);
            peer.WriteThreadUiStates([new(sentinel.ThreadId, normal with { SnoozedUntil = d1, SortIndex = 31 })]);
            Require(vm.Threads.All(thread => thread.ThreadId != sentinel.ThreadId) &&
                State(sentinel.ThreadId).SnoozedUntil == d1, "elapsed sentinel is not a mounted local owner");
            Require(PumpUntil(() => State(sentinel.ThreadId).SnoozedUntil is null, TimeSpan.FromSeconds(14)),
                "actual D1 timer or its existing BUSY retry completed durable prune");
            Require(DateTimeOffset.UtcNow < d2 && State(target.ThreadId) == expectedD2 &&
                Receipt(target.ThreadId) == renewed && Clears(target.ThreadId) == 0 &&
                Updates(target.ThreadId) == targetWrites && State(mismatch.ThreadId) == peerMismatch &&
                Updates(mismatch.ThreadId) == mismatchWrites && Clears(mismatch.ThreadId) == 0,
                "actual prune preserved both future deadlines and new durable owner metadata");
            Console.WriteLine("Native snooze expiry peer projection preflight: actual D1 timer/retry pruned invisible elapsed sentinel; exact peer D2 generation and D3 mismatch retained, zero target writes.");

            if (policyRevision)
            {
                // This is a valid present-day tracked D2, not a malformed or
                // unsupported row. The mounted D1 action belongs to the stale
                // raw policy, and cannot borrow this new notification authority.
                var trusted = peer.ReadAutoSettleSnoozeObservation(peer.GetThread(target.ThreadId)!, expectedD2);
                Require(trusted is { Kind: AutoSettleSnoozeObservationKind.Tracked, State: { } current, Witness: not null } &&
                    current == expectedD2 && current.SnoozedUntil is { } currentDeadline && currentDeadline.EqualsExact(d2) &&
                    Receipt(target.ThreadId) == renewed && peer.ReadSetting(AutoSettlePolicy.SettingKey) == expectedPolicyRaw &&
                    expectedPolicyRaw != policyRaw && peer.ReadSetting("desktop.sidebar.auto-settle-snooze-capture.v2") == originalEpoch,
                    "exact independently read D2 is tracked under new revision in the unchanged enrollment epoch");
                Require(!PumpUntil(() => vm.IsSnoozed(Owner(target.ThreadId)) ||
                    Updates(target.ThreadId) != targetWrites || Clears(target.ThreadId) != 0, TimeSpan.FromSeconds(2)),
                    "stale policy observation does not schedule a delayed projection or durable write");
                Require(DateTimeOffset.UtcNow < d2 && !vm.IsSnoozed(Owner(target.ThreadId)) && Row(target.ThreadId) is null &&
                    !vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                    !vm.IsSnoozed(Owner(mismatch.ThreadId)) &&
                    State(target.ThreadId) == expectedD2 && Receipt(target.ThreadId) == renewed &&
                    Updates(target.ThreadId) == targetWrites && Clears(target.ThreadId) == 0 &&
                    State(mismatch.ThreadId) == peerMismatch && Updates(mismatch.ThreadId) == mismatchWrites &&
                    peer.ReadSetting(AutoSettlePolicy.SettingKey) == expectedPolicyRaw &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                    peer.ReadComposerDraft(foreground.ThreadId) == draft && State(foreground.ThreadId) == foregroundState,
                    "new valid D2 under changed raw policy cannot restore an old D1 mounted claim or write any state");
                Console.WriteLine("Native snooze expiry peer projection policy guard accepted: exact new tracked D2 in unchanged epoch under rotated raw policy; old D1 projection refused, durable state unchanged.");
                return;
            }

            // Genuine OLD red: D1 local expiry discards the local state and stops
            // its final timer even though the independent durable D2 was retained.
            Require(PumpUntil(() => vm.IsSnoozed(Owner(target.ThreadId)) &&
                vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId &&
                    row.SnoozedUntil is { } deadline && deadline.EqualsExact(d2) &&
                    row.SnoozeWakeClaim is { State: { } state,
                        Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } } claim &&
                    state == expectedD2 && !ReferenceEquals(claim, original.SnoozeWakeClaim)),
                TimeSpan.FromSeconds(3)),
                "peer D2 retained by durable prune must restore the same mounted snoozed owner and fresh claim");
            Require(!vm.IsSnoozed(Owner(mismatch.ThreadId)) && Row(mismatch.ThreadId) is null &&
                State(mismatch.ThreadId) == peerMismatch && Updates(mismatch.ThreadId) == mismatchWrites &&
                Updates(target.ThreadId) == targetWrites && Clears(target.ThreadId) == 0 &&
                Receipt(target.ThreadId) == renewed && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == draft, "read-only same-owner refresh never adopts other metadata or writes any target state");
            ExpandShelf();
            Require(PumpUntil(() => Row(target.ThreadId)?.DataContext is ThreadRow current &&
                current.SnoozedUntil is { } shown && shown.EqualsExact(d2) &&
                !ReferenceEquals(current.SnoozeWakeClaim, original.SnoozeWakeClaim), TimeSpan.FromSeconds(2)) &&
                DateTimeOffset.UtcNow < d2, "actual physical mounted shelf shows renewed D2 before expiry");
            Console.WriteLine("Native snooze expiry peer projection guard: same mounted D2 restored read-only; other metadata mismatch denied; no extra durable write.");

            // Only the ordinary already-existing actual timer may now clear D2.
            Require(PumpUntil(() => Clears(target.ThreadId) == 1 && State(target.ThreadId) == normal &&
                !vm.IsSnoozed(Owner(target.ThreadId)) && Row(target.ThreadId) is null, TimeSpan.FromSeconds(14)),
                "rearmed genuine native timer clears exactly D2 and removes its physical row");
            var woke = Receipt(target.ThreadId);
            Require(DateTimeOffset.UtcNow >= d2 && woke.State == 1 && woke.Generation == renewed.Generation &&
                woke.Deadline is null && woke.Wake == Stamp(d2.ToUniversalTime()) &&
                ClearedDeadline(target.ThreadId) == Stamp(d2) && Updates(target.ThreadId) == targetWrites + 1 &&
                Clears(target.ThreadId) == 1 && State(mismatch.ThreadId) == peerMismatch &&
                Clears(mismatch.ThreadId) == 0 && Updates(mismatch.ThreadId) == mismatchWrites,
                "only exact renewed D2 expiry records its original timer wake; D1 never cleared or forged");
            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
            Require(Sweep(d2.AddDays(1).AddTicks(-1)) == 0 && Sweep(d2.AddDays(1)) == 0 &&
                !State(target.ThreadId).IsSettled, "renewed exact D2 uses the strict original inactivity boundary");
            Require(Sweep(d2.AddDays(1).AddTicks(1)) == 1 &&
                State(target.ThreadId) == (normal with { IsSettled = true, SettledAt = d2.ToUniversalTime() }) &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                Sweep(d2.AddDays(2)) == 0 && Clears(target.ThreadId) == 1 &&
                State(mismatch.ThreadId) == peerMismatch && !State(mismatch.ThreadId).IsSettled &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft && State(foreground.ThreadId) == foregroundState &&
                peer.ReadSetting(AutoSettlePolicy.SettingKey) == policyRaw && peer.ReadComposerQueue().Count == 0 &&
                peer.ListThreads().Sum(thread => thread.Turns.Count) == 2 && !File.Exists(database + ".schedules.db"),
                "exact D2 one-time opt-in settlement, other owner and foreground unchanged; no new schedule or action");
            Console.WriteLine("Native snooze expiry peer projection accepted: real D1 timer/retry read-only restored D2, actual timer clears exact D2 once, strict wake anchor and mismatch protection.");

            Button? Row(string id) => shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            void ExpandShelf()
            {
                if (vm.IsSnoozedSectionOpen) return;
                header.BringIntoView();
                Require(PumpUntil(() => header.IsEffectivelyVisible && header.IsEffectivelyEnabled &&
                    header.Bounds.Width > 0 && header.Bounds.Height > 0 &&
                    header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window) is { } hitPoint &&
                    window.InputHitTest(hitPoint) is Visual hit && (hit == header || header.IsVisualAncestorOf(hit)),
                    TimeSpan.FromSeconds(2)), "actual native Snoozed header owns physical hit");
                var point = Center(header, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(80);
                Require(vm.IsSnoozedSectionOpen, "actual physical header expands shelf");
            }
        }
        finally
        {
            Trace.Listeners.Remove(trace);
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            window.Close();
        }

        LiberCode.Contracts.ThreadRecord Owner(string id) => vm.Threads.Single(thread => thread.ThreadId == id);
        ThreadUiState State(string id) => peer.ReadThreadUiStates()[id];

        int Updates(string id) => Count("SELECT count(*) FROM fixture_expiry_peer_updates WHERE thread_id=$id;", id);
        int Clears(string id) => Count("SELECT count(*) FROM fixture_expiry_peer_clears WHERE thread_id=$id;", id);
        int Count(string sql, string id)
        {
            using var command = audit.CreateCommand();
            command.CommandText = sql; command.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        string? ClearedDeadline(string id)
        {
            using var command = audit.CreateCommand();
            command.CommandText = "SELECT old_deadline FROM fixture_expiry_peer_clears WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteScalar() as string;
        }
        (int State, string Generation, string? Deadline, string? Wake) Receipt(string id)
        {
            using var command = audit.CreateCommand();
            command.CommandText = "SELECT state,generation,pending_deadline,last_wake_utc FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", id);
            using var rows = command.ExecuteReader();
            Require(rows.Read(), "exact synthetic owner has one durable snooze observation");
            var receipt = (rows.GetInt32(0), rows.GetString(1), rows.IsDBNull(2) ? null : rows.GetString(2),
                rows.IsDBNull(3) ? null : rows.GetString(3));
            Require(!rows.Read(), "exactly one observation receipt per owner");
            return receipt;
        }
        int Sweep(DateTimeOffset now)
        {
            var total = 0;
            for (var i = 0; i < 8; i++) total += vm.RunLocalAutoSettleSweep(now);
            return total;
        }
        static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
        static bool PumpUntil(Func<bool> condition, TimeSpan limit)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < limit)
            {
                if (condition()) return true;
                using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
                Dispatcher.UIThread.MainLoop(slice.Token);
                Pump(15);
            }
            return condition();
        }
    }
}
