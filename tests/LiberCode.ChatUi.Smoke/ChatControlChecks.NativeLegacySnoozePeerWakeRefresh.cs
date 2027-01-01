using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Peer already woke an opted-out snooze: the stale physical Wake may refresh, never write twice.
    // Native supplementary regression, not a separate frozen T3 declaration.
    internal static void NativeLegacySnoozePeerWakeRefresh()
    {
        const string draft = "Preserve the unrelated current draft.";
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "fixture.db");
        var project = Guid.NewGuid().ToString("N");
        using var store = new SqliteOrchestrationEngine(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "actual synthetic ordinary local project");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        Require(AutoSettlePolicy.TryRead(store.ReadSetting(AutoSettlePolicy.SettingKey), out var off) && !off.Enabled,
            "default off; policy remains untouched");
        var target = store.CreateThread(project, "Fixture", "Already woken by peer", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var control = store.CreateThread(project, "Fixture", "Ordinary legacy control", Selection);
        var mismatch = store.CreateThread(project, "Fixture", "Peer changed other metadata", Selection);
        var normal = new ThreadUiState(false, false, false, null, false, 2, "preserved branch", null);
        var mismatchBase = normal with { SortIndex = 5 };
        store.WriteThreadUiStates([
            KeyValuePair.Create(target.ThreadId, normal),
            KeyValuePair.Create(foreground.ThreadId, normal),
            KeyValuePair.Create(control.ThreadId, normal),
            KeyValuePair.Create(mismatch.ThreadId, mismatchBase)
        ]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        audit.Open();
        using (var witness = audit.CreateCommand())
        {
            // Disposable fixture witness: count only actual deadline clears,
            // not the independent peer reschedules, and never write product data.
            witness.CommandText = """
                CREATE TABLE fixture_wake_clears(thread_id TEXT NOT NULL);
                CREATE TABLE fixture_wake_ui_updates(thread_id TEXT NOT NULL);
                CREATE TRIGGER fixture_wake_update AFTER UPDATE ON thread_ui_state
                    BEGIN INSERT INTO fixture_wake_ui_updates VALUES(NEW.thread_id); END;
                CREATE TRIGGER fixture_wake_clear AFTER UPDATE OF snoozed_until ON thread_ui_state
                    WHEN OLD.snoozed_until IS NOT NULL AND NEW.snoozed_until IS NULL
                    BEGIN INSERT INTO fixture_wake_clears VALUES(NEW.thread_id); END;
                """;
            witness.ExecuteNonQuery();
        }
        var vm = new MainWindowViewModel(store)
        { IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId) };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 420, Height = 850, Content = sidebar };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == draft && vm.Providers.Count == 0,
                "actual mounted foreground remains independent");
            var d1 = DateTimeOffset.UtcNow.AddHours(1);
            vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId), d1);
            vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == control.ThreadId), d1);
            vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == mismatch.ThreadId), d1);
            WaitFor(() => State(target.ThreadId) == (normal with { SnoozedUntil = d1 }) &&
                State(control.ThreadId) == (normal with { SnoozedUntil = d1 }) &&
                State(mismatch.ThreadId) == (mismatchBase with { SnoozedUntil = d1 }),
                "actual explicit legacy snoozes preserve the separate target, mismatch and live control");
            var header = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            if (!vm.IsSnoozedSectionOpen) Press(header);
            var shelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            WaitFor(() => vm.IsSnoozedSectionOpen && Row(target.ThreadId) is not null &&
                Row(control.ThreadId) is not null && Row(mismatch.ThreadId) is not null,
                "actual rendered Snoozed shelf has all three legacy owners");
            var captured = Row(target.ThreadId)!;
            var original = (ThreadRow)captured.DataContext!;
            Require(original.SnoozedUntil == d1 &&
                original.SnoozeWakeClaim?.Observation is { Kind: AutoSettleSnoozeObservationKind.Unsupported, Witness: null },
                "legacy opted-out owner had no automatic wake authority");
            var staleWake = HoverWake(captured);
            // Actual independent persisted CAS, not a simulated or fabricated UI update.
            Require(peer.TryWakeUnobservedSidebarThread(peer.GetThread(target.ThreadId)!, State(target.ThreadId), DateTimeOffset.UtcNow) == normal &&
                State(target.ThreadId) == normal && Clears(target.ThreadId) == 1 &&
                ReferenceEquals(Row(target.ThreadId)?.DataContext, original),
                "peer cleared exactly one deadline, mounted old row remains captured");
            var targetWrites = Updates(target.ThreadId);
            Press(staleWake);
            Require(State(target.ThreadId) == normal && Clears(target.ThreadId) == 1 &&
                Updates(target.ThreadId) == targetWrites,
                "stale physical Wake never repeats the peer's durable clear or writes other UI state");
            Console.WriteLine("Native legacy snooze peer Wake preflight: actual mounted opted-out owner, independent peer NULL clear exactly once, stale physical Wake writes zero additional clears.");
            // Expected old red: legacy read currently refuses NULL snoozed_until,
            // so cannot refresh that exact same owner's already-awake projection.
            WaitFor(() => Row(target.ThreadId) is null &&
                !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)),
                "legacy NULL refresh: stale click removes the peer-awakened row without another write");
            // Same durable owner, but its peer changed other UI state together
            // with clearing the deadline. That observation must not be adopted.
            var mismatchRow = Row(mismatch.ThreadId)!;
            var mismatchProjection = (ThreadRow)mismatchRow.DataContext!;
            var oldMismatch = mismatchBase with { SnoozedUntil = d1 };
            Require(mismatchProjection.SnoozedUntil == d1 &&
                mismatchProjection.SnoozeWakeClaim is { State: { } projectedMismatch,
                    Observation: { Kind: AutoSettleSnoozeObservationKind.Unsupported, Witness: null } } &&
                projectedMismatch == oldMismatch,
                "actual third legacy row has a captured exact pre-peer UI state");
            var mismatchWake = HoverWake(mismatchRow);
            var peerChanged = mismatchBase with { SortIndex = 90, Branch = "peer/changed" };
            var mismatchWritesBeforePeer = Updates(mismatch.ThreadId);
            peer.WriteThreadUiStates([KeyValuePair.Create(mismatch.ThreadId, peerChanged)]);
            Require(State(mismatch.ThreadId) == peerChanged && Clears(mismatch.ThreadId) == 1 &&
                Updates(mismatch.ThreadId) == mismatchWritesBeforePeer + 1 &&
                ReferenceEquals(Row(mismatch.ThreadId)?.DataContext, mismatchProjection),
                "peer changed rank and branch while clearing deadline in one real same-owner write");
            var mismatchWrites = Updates(mismatch.ThreadId);
            var mismatchedOwner = peer.GetThread(mismatch.ThreadId)!;
            Require(peer.ReadAutoSettleSnoozeObservation(mismatchedOwner, oldMismatch) is
                { Kind: AutoSettleSnoozeObservationKind.Denied, State: null, Witness: null } &&
                peer.TryWakeUnobservedSidebarThread(mismatchedOwner, oldMismatch, DateTimeOffset.UtcNow) is null &&
                Updates(mismatch.ThreadId) == mismatchWrites,
                "nondeadline mismatch refuses both exact store refresh and stale narrow wake without writes");
            Press(mismatchWake);
            WaitFor(() => Row(mismatch.ThreadId)?.DataContext is ThreadRow denied && denied.SnoozedUntil == d1 &&
                denied.SnoozeWakeClaim is { State: { } capturedState,
                    Observation: { Kind: AutoSettleSnoozeObservationKind.Denied, State: null, Witness: null } } &&
                capturedState == oldMismatch && !ReferenceEquals(denied.SnoozeWakeClaim, mismatchProjection.SnoozeWakeClaim),
                "stale physical Wake retires its claim but does not adopt peer changed nondeadline metadata");
            Require(vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == mismatch.ThreadId)) &&
                State(mismatch.ThreadId) == peerChanged && Clears(mismatch.ThreadId) == 1 &&
                Updates(mismatch.ThreadId) == mismatchWrites,
                "peer changed branch/rank and null deadline stay durable, mismatched local projection unchanged; no extra write");
            Console.WriteLine("Native legacy snooze peer mismatch guard: actual same-owner rank/branch+NULL peer write; stale observation and physical Wake refused, no adoption or extra UI-state write.");

            Require(State(control.ThreadId) == (normal with { SnoozedUntil = d1 }) && Clears(control.ThreadId) == 0,
                "unrelated legacy deadline and row unaffected by refresh");
            var controlWrites = Updates(control.ThreadId);
            Press(HoverWake(Row(control.ThreadId)!));
            WaitFor(() => State(control.ThreadId) == normal && Row(control.ThreadId) is null,
                "fresh unsupported physical Wake still works");
            Require(Clears(target.ThreadId) == 1 && Updates(target.ThreadId) == targetWrites &&
                Clears(control.ThreadId) == 1 && Updates(control.ThreadId) == controlWrites + 1 &&
                State(mismatch.ThreadId) == peerChanged && Updates(mismatch.ThreadId) == mismatchWrites &&
                store.ReadSetting(AutoSettlePolicy.SettingKey) is null &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft &&
                peer.ReadThreadUiStates()[foreground.ThreadId] == normal &&
                peer.ReadComposerQueue().Count == 0 && peer.ListThreads().Sum(thread => thread.Turns.Count) == 1,
                "legacy peer refresh and positive control preserve opt-out, exact rank/branch and independent draft");
            Console.WriteLine("Native legacy snooze peer Wake refresh accepted: already-awake exact owner refreshes without duplicating durable clear, fresh legacy Wake remains available.");

            Button? Row(string id) => shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

            Button HoverWake(Button row)
            {
                row.BringIntoView();
                window.MouseMove(Center(row, window));
                var wake = row.GetVisualAncestors().OfType<Grid>().First(grid => grid.Classes.Contains("settled"))
                    .Children.OfType<Button>().Single(button => button.Classes.Contains("undoSettle"));
                WaitFor(() => wake.IsEffectivelyVisible && wake.IsEffectivelyEnabled &&
                    ReferenceEquals(wake.DataContext, row.DataContext) && Hit(wake),
                    "hover exposes the exact mounted Wake button at its physical point");
                return wake;
            }
        }
        finally
        {
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            window.Close();
        }

        ThreadUiState State(string id) => peer.ReadThreadUiStates()[id];

        int Clears(string id)
        {
            using var count = audit.CreateCommand();
            count.CommandText = "SELECT count(*) FROM fixture_wake_clears WHERE thread_id=$id;";
            count.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        int Updates(string id)
        {
            using var count = audit.CreateCommand();
            count.CommandText = "SELECT count(*) FROM fixture_wake_ui_updates WHERE thread_id=$id;";
            count.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
            control.Bounds.Height / 2), window) is { } point &&
            window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        void Press(Button control)
        {
            control.BringIntoView();
            WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                control.Bounds.Width > 0 && control.Bounds.Height > 0 && Hit(control),
                "actual native sidebar action owns the physical pointer target");
            var point = Center(control, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

    }
}
