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
    /// <summary>Real mounted expiry timer meets a synthetic writer reservation.
    /// The UI becomes effectively awake, but the durable deadline is not lost;
    /// after writer release a bounded native retry clears exactly that deadline
    /// and supplies its original UTC wake timestamp to the opt-in idle policy.
    /// No provider, real database or private reflection participates.</summary>
    internal static void NativeSnoozeExpiryBusyRetry() => NativeSnoozeExpiryBusyRetryCore(ExpiryRetryCheck.Original);

    internal static void NativeSnoozeExpiryBusyRetryGuards()
    {
        NativeSnoozeExpiryBusyRetryCore(ExpiryRetryCheck.PeerReschedule);
        NativeSnoozeExpiryBusyRetryCore(ExpiryRetryCheck.HostClose);
        NativeSnoozeExpiryBusyRetryCore(ExpiryRetryCheck.PermanentFailure);
    }

    private enum ExpiryRetryCheck { Original, PeerReschedule, HostClose, PermanentFailure }

    private static void NativeSnoozeExpiryBusyRetryCore(ExpiryRetryCheck check)
    {
        const string draft = "Keep the unrelated foreground draft.";
        using var directory = new TempInspectorFindDirectory();
        var database = Path.Combine(directory.Root.FullName, "expiry-retry-fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        var project = Guid.NewGuid().ToString("N");
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _), "register isolated local project");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled &&
            AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out var policy) &&
            store.TryWriteAutoSettlePolicy(null, policy.Serialize()!), "explicitly enroll synthetic one-day policy");

        var target = store.CreateThread(project, "Fixture", "Transient expiry owner", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Unrelated foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var normal = new ThreadUiState(false, false, false, null, true, 17, null, null);
        var foregroundState = normal with { SortIndex = 18 };
        store.WriteThreadUiStates([new(target.ThreadId, normal), new(foreground.ThreadId, foregroundState)]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        using var raw = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        raw.Open();
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId) };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        using var busyTrace = new NativeExpiryBusyTrace();
        Trace.Listeners.Add(busyTrace);
        try
        {
            window.Show(); window.Activate();
            Require(PumpUntil(() => vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == draft && vm.Providers.Count == 0 && window.IsActive, TimeSpan.FromSeconds(5)),
                "actual mounted desktop owns unrelated foreground; fixture providers inert");
            var owner = vm.Threads.Single(thread => thread.ThreadId == target.ThreadId);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
            vm.Snooze(owner, deadline);
            Require(PumpUntil(() => vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                peer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil == deadline, TimeSpan.FromSeconds(2)),
                "ordinary native snooze route persists a future deadline and projects the target into Snoozed");
            var snoozedHeader = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            var snoozedShelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            if (!vm.IsSnoozedSectionOpen)
            {
                snoozedHeader.BringIntoView();
                Require(PumpUntil(() => snoozedHeader.IsEffectivelyVisible &&
                    snoozedHeader.IsEffectivelyEnabled && snoozedHeader.Bounds.Width > 0 &&
                    snoozedHeader.Bounds.Height > 0 && Hit(snoozedHeader), TimeSpan.FromSeconds(2)),
                    "actual native snoozed shelf header owns physical pointer target");
                var point = Center(snoozedHeader, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(80);
            }
            Require(PumpUntil(() => vm.IsSnoozedSectionOpen && RowIn(snoozedShelf) is not null,
                TimeSpan.FromSeconds(2)), "expanded real Snoozed shelf visibly owns the exact target row before contention");
            var before = Receipt();
            Require(before.State == 0 && before.Deadline == Stamp(deadline) && before.Wake is null && before.Generation.Length == 32,
                "prior exact observed pending generation belongs to the ordinary snooze");

            // Install an independent synthetic write witness before contention.
            // This trigger only counts actual clears of this exact fixture row;
            // unrelated updates, repeated no-op updates and failed transactions
            // cannot satisfy the evidence.
            using (var instrumentation = OpenWriter())
            using (var setup = instrumentation.CreateCommand())
            {
                setup.CommandText = """
                    CREATE TABLE expiry_retry_watched_owner(thread_id TEXT PRIMARY KEY);
                    INSERT INTO expiry_retry_watched_owner VALUES($id);
                    CREATE TABLE expiry_retry_clear_receipt(old_deadline TEXT NOT NULL);
                    CREATE TRIGGER expiry_retry_observe_clear AFTER UPDATE OF snoozed_until ON thread_ui_state
                    WHEN OLD.snoozed_until IS NOT NULL AND NEW.snoozed_until IS NULL
                      AND EXISTS(SELECT 1 FROM expiry_retry_watched_owner WHERE thread_id=OLD.thread_id)
                    BEGIN INSERT INTO expiry_retry_clear_receipt VALUES(OLD.snoozed_until); END;
                    """;
                setup.Parameters.AddWithValue("$id", target.ThreadId);
                setup.ExecuteNonQuery();
            }
            Require(DateTimeOffset.UtcNow < deadline && Clears() == 0,
                "writer contention begins before the actual due deadline");

            if (check == ExpiryRetryCheck.PermanentFailure)
            {
                // The exact synthetic trigger rejects ONLY an attempted clear
                // of our fixture owner. A rolled-back independent probe
                // establishes primary SQLITE_CONSTRAINT (not BUSY/LOCKED)
                // before actual dispatcher expiry runs with no writer held.
                using (var rejector = OpenWriter())
                {
                    using (var setup = rejector.CreateCommand())
                    {
                        setup.CommandText = """
                            CREATE TRIGGER expiry_retry_reject_clear BEFORE UPDATE OF snoozed_until ON thread_ui_state
                            WHEN OLD.snoozed_until IS NOT NULL AND NEW.snoozed_until IS NULL
                              AND EXISTS(SELECT 1 FROM expiry_retry_watched_owner WHERE thread_id=OLD.thread_id)
                            BEGIN SELECT RAISE(ABORT, 'synthetic permanent expiry rejection'); END;
                            """;
                        setup.ExecuteNonQuery();
                    }
                    using (var probe = rejector.BeginTransaction(deferred: false))
                    using (var command = rejector.CreateCommand())
                    {
                        command.Transaction = probe;
                        command.CommandText = "UPDATE thread_ui_state SET snoozed_until=NULL WHERE thread_id=$id AND snoozed_until=$deadline;";
                        command.Parameters.AddWithValue("$id", target.ThreadId);
                        command.Parameters.AddWithValue("$deadline", Stamp(deadline));
                        var rejected = false;
                        try { command.ExecuteNonQuery(); }
                        catch (SqliteException error) when (error.SqliteErrorCode == 19 && error.SqliteExtendedErrorCode == 1811)
                        { rejected = true; }
                        Require(rejected, "independent synthetic probe proves exact non-busy constraint failure for the clear");
                        probe.Rollback();
                    }
                }
                Require(DateTimeOffset.UtcNow < deadline && Receipt() == before && Clears() == 0 &&
                    RowIn(snoozedShelf) is not null,
                    "constraint fixture ready before deadline, original pending generation untouched, no writer reservation held");
                var warningBefore = busyTrace.Count;
                Require(PumpUntil(() => busyTrace.Count > warningBefore && RowIn(snoozedShelf) is null &&
                    !vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                    !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)),
                    TimeSpan.FromSeconds(12)),
                    "actual deadline invokes permanent-failure path and retires visible snooze presentation");
                Require(busyTrace.Count == warningBefore + 1 && DateTimeOffset.UtcNow >= deadline &&
                    ReadDeadline() == Stamp(deadline) && Receipt() == before && Clears() == 0 &&
                    !peer.ReadThreadUiStates()[target.ThreadId].IsSettled,
                    "permanent failure leaves exact durable pending deadline after one real warning");
                using (var repair = OpenWriter())
                using (var drop = repair.CreateCommand())
                {
                    drop.CommandText = "DROP TRIGGER expiry_retry_reject_clear;";
                    drop.ExecuteNonQuery();
                }
                // If a mistaken generic retry had been queued, it could
                // now successfully clear the deadline after trigger removal.
                Require(!PumpUntil(() => Clears() != 0 || busyTrace.Count != warningBefore + 1, TimeSpan.FromSeconds(3)),
                    "permanent rejection does not schedule a later automatic expiry retry after the synthetic trigger is removed");
                Require(ReadDeadline() == Stamp(deadline) && Receipt() == before && Clears() == 0 &&
                    !peer.ReadThreadUiStates()[target.ThreadId].IsSettled &&
                    peer.ReadThreadUiStates()[foreground.ThreadId] == foregroundState &&
                    peer.ReadComposerDraft(foreground.ThreadId) == draft && peer.ReadComposerQueue().Count == 0,
                    "permanent rejection and trigger removal preserve exact target pending state and unrelated owner");
                Console.WriteLine("Native snooze expiry busy retry guard accepted: real non-busy constraint failure; no retry after synthetic rejection removed, exact original deadline/generation retained.");
                return;
            }

            var busyBefore = busyTrace.Count;
            using (var blocker = OpenWriter())
            using (var reservation = blocker.BeginTransaction(deferred: false))
            {
                // A real, independent SQLite writer reservation prevents the
                // desktop's BEGIN IMMEDIATE expiry transaction from proceeding.
                // Keep it held while the actual dispatcher expiry callback runs
                // and the native Snoozed collection publishes an awake owner.
                Require(PumpUntil(() => busyTrace.Count > busyBefore && !vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId) &&
                    !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)) && RowIn(snoozedShelf) is null,
                    TimeSpan.FromSeconds(12)), "actual timer reports the existing DB failure diagnostic and removes the visible shelf row while writer remains held");
                Require(busyTrace.Count == busyBefore + 1 && DateTimeOffset.UtcNow >= deadline && ReadDeadline() == Stamp(deadline) &&
                    Clears() == 0 && Receipt() == before && !peer.ReadThreadUiStates()[target.ThreadId].IsSettled,
                    "under real writer contention UI is awake but exact persisted expiry is still pending; no durable wake or settle");
                Require(vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                    peer.ReadComposerDraft(foreground.ThreadId) == draft,
                    "foreground draft unaffected while expiry is blocked");
                Console.WriteLine("Native snooze expiry busy retry preflight: actual dispatcher woke UI under live SQLite writer, zero durable clears, exact pending deadline and generation retained.");
                reservation.Rollback();
            }

            if (check == ExpiryRetryCheck.PeerReschedule)
            {
                // No dispatcher pump since releasing the writer. A separate
                // peer now replaces the exact expired pending generation with
                // a genuinely future deadline. Add an independent previously
                // invisible, elapsed synthetic sentinel to prove the retry
                // actually performed a durable expiry, rather than merely
                // stopping and incidentally leaving the new deadline alone.
                var peerNow = DateTimeOffset.UtcNow;
                var future = peerNow.AddMinutes(5);
                var replacement = peer.TryWriteObservedAutoSettleSnooze(
                    peer.GetThread(target.ThreadId)!,
                    peer.ReadThreadUiStates()[target.ThreadId], future, peerNow);
                var next = Receipt();
                Require(replacement.Kind == AutoSettleSnoozeObservationKind.Tracked &&
                    replacement.State == (normal with { SnoozedUntil = future }) &&
                    next.State == 0 && next.Generation != before.Generation &&
                    next.Deadline == Stamp(future) && next.Wake is null && Clears() == 0,
                    "independent observed peer reschedule creates a distinct future generation without clearing the old one");
                var sentinel = peer.CreateThread(project, "Fixture", "Previously invisible elapsed control", Selection);
                peer.WriteThreadUiStates([new(sentinel.ThreadId, normal with { SnoozedUntil = deadline, SortIndex = 19 })]);
                Require(vm.Threads.All(thread => thread.ThreadId != sentinel.ThreadId) &&
                    peer.ReadThreadUiStates()[sentinel.ThreadId].SnoozedUntil == deadline,
                    "sentinel expiry was never a visible timer owner in the mounted host");
                Require(PumpUntil(() => peer.ReadThreadUiStates()[sentinel.ThreadId].SnoozedUntil is null,
                    TimeSpan.FromSeconds(8)),
                    "actual pending retry must durably prune the newly discovered elapsed sentinel");
                Require(DateTimeOffset.UtcNow < future && ReadDeadline() == Stamp(future) &&
                    Receipt() == next && Clears() == 0 &&
                    peer.ReadThreadUiStates()[target.ThreadId] == (normal with { SnoozedUntil = future }) &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft,
                    "actual retry leaves peer future deadline and its exact generation untouched");
                Console.WriteLine("Native snooze expiry busy retry guard accepted: actual retry clears only elapsed peer sentinel; newer future generation retained.");
                return;
            }

            if (check == ExpiryRetryCheck.HostClose)
            {
                // The warning and pending original deadline distinguish a
                // queued retry from a host whose expiry never ran. Retire the
                // real host synchronously before allowing another dispatcher
                // callback, then leave dispatcher time to cover its due retry.
                var busyAtClose = busyTrace.Count;
                vm.CloseOrchestration();
                window.Close();
                Require(!PumpUntil(() => Clears() != 0 || busyTrace.Count != busyAtClose, TimeSpan.FromSeconds(3)),
                    "closed host performs no later retry even though writer was released");
                Require(ReadDeadline() == Stamp(deadline) && Receipt() == before && Clears() == 0 &&
                    !peer.ReadThreadUiStates()[target.ThreadId].IsSettled &&
                    peer.ReadThreadUiStates()[foreground.ThreadId] == foregroundState &&
                    peer.ReadComposerDraft(foreground.ThreadId) == draft,
                    "host retirement retains the exact durable expiry for its next legitimate owner");
                Console.WriteLine("Native snooze expiry busy retry guard accepted: closed host retires pending retry; original durable deadline/generation and foreground draft retained.");
                return;
            }

            // Do not directly invoke the store expiry, scheduler sweep, wake
            // action, timer callback, VM reload or any other user event here.
            // Only actual dispatcher time may complete the durable retry.
            var retried = PumpUntil(() => ReadDeadline() is null && Clears() == 1, TimeSpan.FromSeconds(8));
            if (!retried && ReadDeadline() == Stamp(deadline) && Clears() == 0 && Receipt() == before)
                Console.WriteLine("Native snooze expiry busy retry old outcome: after writer release actual timer remains stopped; durable expired deadline and pending wake receipt never clear.");
            Require(retried, "durable snooze expiry must retry after a transient writer releases, without user action or remount");
            var woke = Receipt();
            Require(woke.State == 1 && woke.Generation == before.Generation && woke.Deadline is null &&
                woke.Wake == Stamp(deadline) && ClearedDeadline() == Stamp(deadline) &&
                peer.ReadThreadUiStates()[target.ThreadId] == normal &&
                !vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId),
                "retry clears exactly the original deadline once and promotes its existing generation using the saved deadline, not retry time");
            Require(DateTimeOffset.UtcNow > deadline && Clears() == 1 &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft,
                "actual delayed wake and independent foreground remain stable");

            // The durable snooze wake is usable by the real foreground sweep;
            // a synthetic policy clock avoids waiting a day of wall time.
            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
            int Sweep(DateTimeOffset now)
            {
                var applied = 0;
                for (var i = 0; i < 6; i++) applied += vm.RunLocalAutoSettleSweep(now);
                return applied;
            }
            Require(Sweep(deadline.AddDays(1).AddTicks(-1)) == 0 &&
                Sweep(deadline.AddDays(1)) == 0 && !peer.ReadThreadUiStates()[target.ThreadId].IsSettled,
                "retry still observes the original strict one-day wake cutoff");
            Require(Sweep(deadline.AddDays(1).AddTicks(1)) == 1 &&
                peer.ReadThreadUiStates()[target.ThreadId] == (normal with { IsSettled = true, SettledAt = deadline }) &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == target.ThreadId),
                "after original wake cutoff actual desktop settles the owner once at the saved deadline");
            Require(Sweep(deadline.AddDays(2)) == 0 && Clears() == 1 &&
                peer.GetEvents(target.ThreadId).Count(evt => evt.EventType == "thread.auto_settled_locally") == 1 &&
                peer.GetThread(target.ThreadId)?.Turns.Count == 1 &&
                peer.ReadThreadUiStates()[foreground.ThreadId] == foregroundState &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft && peer.ReadComposerQueue().Count == 0 &&
                !File.Exists(database + ".schedules.db"),
                "one durable wake and one settlement; unrelated owner, draft, transcript, queue and schedule catalog untouched");
            Console.WriteLine("Native snooze expiry busy retry accepted: actual transient writer, awake UI, bounded durable retry, exact saved deadline/generation, strict single opt-in settlement.");
        }
        finally
        {
            Trace.Listeners.Remove(busyTrace);
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            if (window.IsVisible) window.Close();
        }

        Button? RowIn(ItemsControl shelf) =>
            shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == target.ThreadId);

        bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
            control.Bounds.Height / 2), window) is { } point &&
            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        SqliteConnection OpenWriter()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            connection.DefaultTimeout = 1;
            connection.Open();
            return connection;
        }
        string? ReadDeadline()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT snoozed_until FROM thread_ui_state WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", target.ThreadId);
            return command.ExecuteScalar() as string;
        }
        long Clears()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT count(*) FROM expiry_retry_clear_receipt;";
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        string? ClearedDeadline()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT old_deadline FROM expiry_retry_clear_receipt;";
            return command.ExecuteScalar() as string;
        }
        (long State, string Generation, string? Deadline, string? Wake) Receipt()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT state,generation,pending_deadline,last_wake_utc FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", target.ThreadId);
            using var reader = command.ExecuteReader();
            Require(reader.Read(), "exact current fixture observation exists");
            var result = (reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3));
            Require(!reader.Read(), "one observation per fixture owner");
            return result;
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

    // Public TraceListener sees only the existing expiry warning (no private
    // timer inspection). It distinguishes actual attempted/failed durability
    // from an unrelated sidebar projection that merely sees wall time advance.
    private sealed class NativeExpiryBusyTrace : TraceListener
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public override void Write(string? message)
        {
            if (message?.Contains("Could not clear expired thread snoozes:", StringComparison.Ordinal) == true)
                Interlocked.Increment(ref _count);
        }
        public override void WriteLine(string? message) => Write(message);
    }
}
