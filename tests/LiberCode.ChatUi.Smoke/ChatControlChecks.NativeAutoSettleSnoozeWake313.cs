using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadSettlementService.test.ts:313 manual/timer variants.
    // Tests use a newly enrolled disposable local database, then the existing
    // physical Wake action or actual desktop expiry timer. Simulated sweep
    // time is used only to avoid a wall-clock one-day wait.
    internal static void NativeAutoSettleSnoozeWakeManual313() =>
        NativeAutoSettleSnoozeWake313(timerWake: false);

    internal static void NativeAutoSettleSnoozeWakeTimer313() =>
        NativeAutoSettleSnoozeWake313(timerWake: true);

    private static void NativeAutoSettleSnoozeWake313(bool timerWake)
    {
        var mode = timerWake ? "timer" : "manual";
        const string foregroundDraft = "Keep the unrelated foreground draft.";
        var project = Guid.NewGuid().ToString("N");
        using var directory = new TempInspectorFindDirectory();
        var database = Path.Combine(directory.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "real local project registration for the disposable fixture");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled,
            "ordinary fixture policy starts OFF");
        Require(AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out var enabled) &&
            store.TryWriteAutoSettlePolicy(null, enabled.Serialize()!),
            "real explicit opt-in enrolls the disposable one-day policy");

        var target = store.CreateThread(project, "Fixture", "Wake target", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var generic = store.CreateThread(project, "Fixture", "Generic-clear control", Selection);
        store.AppendTurn(generic.ThreadId, "Control prompt.", "Control answer.", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Independent foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, foregroundDraft);
        var normal = new ThreadUiState(false, false, false, null, true, null, null, null);
        store.WriteThreadUiStates([
            KeyValuePair.Create(target.ThreadId, normal),
            KeyValuePair.Create(generic.ThreadId, normal),
            KeyValuePair.Create(foreground.ThreadId, normal)
        ]);

        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        using var raw = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        raw.Open();
        var previousActivity = new[] { target.ThreadId, generic.ThreadId }.Select(LastRealActivity).Max();

        var vm = new MainWindowViewModel(store)
        {
            IsSidebarOpen = true, ActiveThread = store.GetThread(foreground.ThreadId)
        };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == foregroundDraft && vm.Providers.Count == 0 && window.IsActive,
                "actual mounted ordinary desktop owns only the independent foreground draft");
            // Remain on the unrelated foreground. Programmatic date setup
            // calls the existing public snooze route; only the actual Wake
            // button or actual timer can end this target's snooze.
            var wakeSource = vm.Threads.Single(thread => thread.ThreadId == target.ThreadId);
            // Compute the short timer deadline only after mounting, so
            // desktop initialization cannot consume the timer setup.
            var deadline = DateTimeOffset.UtcNow.AddSeconds(timerWake ? 6 : 3600);
            vm.Snooze(wakeSource, deadline);
            WaitFor(() => peer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil == deadline &&
                vm.IsSnoozed(wakeSource), "actual ordinary snooze route durably records the exact deadline");
            var snoozedHeader = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            var snoozedShelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            if (!vm.IsSnoozedSectionOpen) Press(snoozedHeader);
            WaitFor(() => vm.IsSnoozedSectionOpen && RowIn(snoozedShelf, target.ThreadId) is not null,
                "expanded native Snoozed shelf visibly owns the target row");

            // The true pending generation must survive the specific wake.
            // Old hosts lack this table, but still reach the behavioral red.
            var hasObservationTable = HasObservationTable();
            var pendingObservation = ReadObservation(target.ThreadId);
            if (hasObservationTable)
                Require(pendingObservation is { State: 0, Wake: null } pending &&
                    pending.PendingDeadline == deadline.ToString("O", CultureInfo.InvariantCulture) &&
                    Guid.TryParseExact(pending.Generation, "N", out _),
                    "actual native snooze owns the exact pending generation and deadline");

            // Control owner takes the generic clear route directly on a
            // separate engine, with no trustworthy UI/timer wake receipt.
            // It must never acquire the new auto-settlement authority.
            var genericDeadline = DateTimeOffset.UtcNow.AddHours(3);
            peer.WriteThreadUiStates([new(generic.ThreadId, normal with { SnoozedUntil = genericDeadline })]);
            peer.WriteThreadUiStates([new(generic.ThreadId, normal)]);
            Require(peer.ReadThreadUiStates()[generic.ThreadId] == normal,
                "independent generic clear leaves ordinary UI metadata awake but owns no wake action");

            DateTimeOffset wakeBefore, wakeAfter;
            if (timerWake)
            {
                Require(DateTimeOffset.UtcNow < deadline && vm.IsSnoozed(wakeSource),
                    "real timer has not expired before bounded native dispatcher wait");
                wakeBefore = deadline;
                // Run real dispatcher timers, not just Headless render ticks:
                // this executes the actual desktop snooze expiry path.
                var limit = System.Diagnostics.Stopwatch.StartNew();
                while (limit.Elapsed < TimeSpan.FromSeconds(10) && !TargetAwake())
                {
                    using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
                    Dispatcher.UIThread.MainLoop(slice.Token);
                    Pump(15);
                }
                wakeAfter = DateTimeOffset.UtcNow;
                Require(wakeAfter >= deadline && TargetAwake(),
                    "the real desktop timer expires the mounted target and clears exactly its durable deadline");
            }
            else
            {
                var row = RowIn(snoozedShelf, target.ThreadId)!;
                var rowPoint = Center(row, window);
                window.MouseMove(rowPoint);
                var wake = row.GetVisualAncestors().OfType<Grid>().First(grid => grid.Classes.Contains("settled"))
                    .Children.OfType<Button>().Single(button => button.Classes.Contains("undoSettle"));
                WaitFor(() => wake.IsEffectivelyVisible && wake.IsEffectivelyEnabled &&
                    wake.DataContext is ThreadRow owner && owner.Thread.ThreadId == target.ThreadId &&
                    wake.Bounds.Width > 0 && Hit(wake),
                    "the exact hovered ordinary snoozed row owns its real visible Wake button");
                wakeBefore = DateTimeOffset.UtcNow;
                Press(wake);
                WaitFor(TargetAwake, "physical Wake moves exactly the target out of Snoozed and clears the durable deadline");
                wakeAfter = DateTimeOffset.UtcNow;
                Require(wakeAfter < deadline, "manual wake is an actual early wake, not timer expiry");
            }

            Require(previousActivity < wakeBefore &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId &&
                vm.ComposerText == foregroundDraft &&
                peer.ReadComposerDraft(foreground.ThreadId) == foregroundDraft &&
                peer.ReadThreadUiStates()[target.ThreadId] == normal &&
                peer.ReadComposerQueue().Count == 0,
                "actual wake happened after the prior activity and preserved unrelated foreground, owner metadata and queue");
            Console.WriteLine($"Native auto-settle snooze wake :313 {mode} preflight: real native wake, durable deadline cleared, older activity and protected foreground intact.");

            // The OLD host has no new observation table. It must still reach
            // the genuine after-cutoff behavior assertion below, rather than
            // failing merely because the new schema is absent.
            var observation = ReadObservation(target.ThreadId);
            var wakeAt = timerWake ? deadline : wakeAfter;
            if (hasObservationTable)
            {
                Require(observation is { State: 1, PendingDeadline: null, Wake: not null } receipt &&
                    receipt.Generation == pendingObservation!.Value.Generation,
                    "actual completed wake owns a fresh durable observation receipt");
                wakeAt = observation!.Value.Wake!.Value;
                Require(timerWake ? wakeAt == deadline : wakeAt >= wakeBefore && wakeAt <= wakeAfter,
                    "manual anchor equals transaction-time wake; timer anchor equals the exact saved deadline");
            }
            Require(previousActivity.AddDays(1).AddTicks(1) < wakeAt.AddDays(1),
                "there is a real interval past the old inactivity cutoff but before the wake cutoff");

            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
            Require(!File.Exists(database + ".schedules.db"),
                "ordinary fixture has no scheduled-task catalog");
            var oldCutoffPast = previousActivity.AddDays(1).AddTicks(1);
            Require(Sweep(oldCutoffPast) == 0 && TargetAwake() && !Settled(generic.ThreadId),
                "after original activity would expire, snooze wake restarts the inactivity window");
            Require(Sweep(wakeAt.AddDays(1).AddTicks(-1)) == 0 && TargetAwake() &&
                Sweep(wakeAt.AddDays(1)) == 0 && TargetAwake(),
                "one tick before and exactly equal to the wake cutoff remain unsettled");

            var applied = Sweep(wakeAt.AddDays(1).AddTicks(1));
            if (!hasObservationTable && applied == 0 && TargetAwake())
                Console.WriteLine($"Native auto-settle snooze wake :313 {mode} old outcome: wake completed, but ordinary idle conversation remains excluded after its restarted inactivity cutoff.");
            Require(applied == 1 && Settled(target.ThreadId) &&
                vm.Threads.Single(thread => thread.ThreadId == target.ThreadId).IsSettled &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == target.ThreadId),
                "native :313 red: actual desktop sweep must settle the ordinary woken owner once its restarted strict cutoff has elapsed");
            Require(hasObservationTable && peer.ReadThreadUiStates()[target.ThreadId].SettledAt == wakeAt &&
                AutoSettleEvents(target.ThreadId) == 1,
                "exact persisted settlement timestamp uses the actual wake anchor and one durable auto-settle receipt");
            Require(Sweep(wakeAt.AddDays(2)) == 0 && AutoSettleEvents(target.ThreadId) == 1 &&
                !Settled(generic.ThreadId) && ReadObservation(generic.ThreadId) is { State: 2, Wake: null } &&
                peer.ReadThreadUiStates()[generic.ThreadId] == normal &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == foregroundDraft &&
                peer.ReadComposerDraft(foreground.ThreadId) == foregroundDraft &&
                peer.ReadComposerQueue().Count == 0 && peer.ListThreads().Sum(thread => thread.Turns.Count) == 2 &&
                !File.Exists(database + ".schedules.db"),
                "repeat sweep, generic clear, current foreground and unrelated synthetic turns remain unchanged");
            Console.WriteLine($"Native auto-settle snooze wake :313 {mode} accepted: actual wake receipt, old/equal/after cutoff, one exact anchor, generic clear excluded.");
        }
        finally
        {
            vm.StopLocalAutoSettle();
            vm.StopLocalScheduledTasks();
            vm.CloseOrchestration();
            window.Close();
        }

        bool Settled(string id) => peer.ReadThreadUiStates()[id].IsSettled;

        bool TargetAwake() => !Settled(target.ThreadId) &&
            peer.ReadThreadUiStates()[target.ThreadId].SnoozedUntil is null &&
            !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)) &&
            !vm.SnoozedThreads.Any(row => row.Thread.ThreadId == target.ThreadId);

        int Sweep(DateTimeOffset at)
        {
            var applied = 0;
            // The actual desktop path bounds each pass; enough passes to
            // visit every small fixture owner even on a busy host.
            for (var index = 0; index < 8; index++)
                applied += vm.RunLocalAutoSettleSweep(at);
            return applied;
        }

        Button? RowIn(ItemsControl shelf, string id) =>
            shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

        bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
            control.Bounds.Height / 2), window) is { } point &&
            window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        void Press(Button control)
        {
            control.BringIntoView();
            WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                control.Bounds.Width > 0 && control.Bounds.Height > 0 && Hit(control),
                "actual native sidebar control owns the physical pointer target");
            var point = Center(control, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        bool HasObservationTable()
        {
            using var command = raw.CreateCommand();
            command.CommandText =
                "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name='auto_settle_snooze_observation_v2';";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
        }

        (int State, string Generation, string? PendingDeadline, DateTimeOffset? Wake)? ReadObservation(string id)
        {
            if (!HasObservationTable()) return null;
            using var command = raw.CreateCommand();
            command.CommandText = """
                SELECT state,generation,pending_deadline,last_wake_utc
                FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;
                """;
            command.Parameters.AddWithValue("$id", id);
            using var rows = command.ExecuteReader();
            if (!rows.Read()) return null;
            var value = (rows.GetInt32(0), Convert.ToString(rows.GetValue(1), CultureInfo.InvariantCulture)!,
                rows.IsDBNull(2) ? null : rows.GetString(2),
                rows.IsDBNull(3) ? (DateTimeOffset?)null : ParseUtc(rows.GetString(3)));
            Require(!rows.Read(), "one durable observation receipt per conversation");
            return value;
        }

        DateTimeOffset LastRealActivity(string id)
        {
            var activity = peer.GetThread(id)?.LastActivityAt ??
                throw new InvalidOperationException("Expected persisted conversation activity.");
            using var command = raw.CreateCommand();
            command.CommandText = """
                SELECT occurred_at FROM events WHERE thread_id=$id
                    AND event_type IN ('thread.created','turn.completed') ORDER BY sequence;
                """;
            command.Parameters.AddWithValue("$id", id);
            using var rows = command.ExecuteReader();
            var events = 0;
            while (rows.Read())
            {
                events++;
                var at = ParseUtc(rows.GetString(0));
                if (at > activity) activity = at;
            }
            Require(events == 2, "fixture contains one creation and one inert completion event");
            return activity;
        }

        int AutoSettleEvents(string id)
        {
            using var command = raw.CreateCommand();
            command.CommandText =
                "SELECT count(*) FROM events WHERE thread_id=$id AND event_type='thread.auto_settled_locally';";
            command.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        static DateTimeOffset ParseUtc(string value)
        {
            Require(DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant) &&
                instant.Offset == TimeSpan.Zero, "exact invariant UTC event timestamp");
            return instant;
        }
    }
}
