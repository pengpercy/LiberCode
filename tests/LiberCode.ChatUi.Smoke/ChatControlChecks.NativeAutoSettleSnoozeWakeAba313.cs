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
    // Supplementary native owner-generation guard for frozen :313.
    // This is final-only: the new durable witness is part of the actual
    // product row, not fabricated by a test or read through private fields.
    internal static void NativeAutoSettleSnoozeWakeAba313()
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
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled,
            "default off before explicit enrollment");
        Require(AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out var enabled) &&
            store.TryWriteAutoSettlePolicy(null, enabled.Serialize()!), "explicit synthetic enrollment");

        var target = store.CreateThread(project, "Fixture", "Same-deadline Wake", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var normal = new ThreadUiState(false, false, false, null, true, null, null, null);
        store.WriteThreadUiStates([
            KeyValuePair.Create(target.ThreadId, normal),
            KeyValuePair.Create(foreground.ThreadId, normal)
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
                CREATE TRIGGER fixture_wake_clear AFTER UPDATE OF snoozed_until ON thread_ui_state
                    WHEN OLD.snoozed_until IS NOT NULL AND NEW.snoozed_until IS NULL
                    BEGIN INSERT INTO fixture_wake_clears VALUES(NEW.thread_id); END;
                """;
            witness.ExecuteNonQuery();
        }
        var owner = peer.GetThread(target.ThreadId)!;
        Require(owner.LastActivityAt is not null, "actual durable target has an activity stamp");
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
            var d2 = d1.AddHours(1);
            vm.Snooze(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId), d1);
            WaitFor(() => State() == (normal with { SnoozedUntil = d1 }),
                "actual direct product snooze creates the starting visible deadline");
            var firstReceipt = Receipt();
            Require(firstReceipt.State == 0 && firstReceipt.Deadline == Stamp(d1) &&
                firstReceipt.Wake is null && Guid.TryParseExact(firstReceipt.Generation, "N", out _),
                "actual starting pending observation owns a distinct generation");
            var header = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            if (!vm.IsSnoozedSectionOpen) Press(header);
            var shelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            WaitFor(() => vm.IsSnoozedSectionOpen && Row() is not null,
                "actual rendered Snoozed shelf has the target");
            var captured = Row()!;
            var original = (ThreadRow)captured.DataContext!;
            var originalClaim = original.SnoozeWakeClaim;
            Require(original.SnoozedUntil == d1 &&
                originalClaim?.Observation is { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null },
                "actual mounted row captured the original D1 witness before peer changes");
            var firstWake = HoverWake(captured);

            // Two genuine independent reschedules; the second restores the
            // exact visible value and prior public UI state, but not the
            // generation that was captured by the original mounted action.
            PeerSnooze(d2);
            var middle = Receipt();
            Require(middle.State == 0 && middle.Deadline == Stamp(d2) &&
                middle.Generation != firstReceipt.Generation && middle.Wake is null,
                "actual peer reschedule moves to D2 under a new generation");
            PeerSnooze(d1);
            var renewed = Receipt();
            Require(renewed.State == 0 && renewed.Deadline == firstReceipt.Deadline &&
                renewed.Generation != firstReceipt.Generation && renewed.Generation != middle.Generation &&
                renewed.Wake is null && State() == (normal with { SnoozedUntil = d1 }) && Clears() == 0 &&
                ReferenceEquals(((ThreadRow)Row()!.DataContext!).SnoozeWakeClaim, originalClaim) &&
                ReferenceEquals(((ThreadRow)firstWake.DataContext!).SnoozeWakeClaim, originalClaim),
                "same visible D1 is a different persisted generation; old physical action still owns only the first claim");

            Press(firstWake);
            WaitFor(() => Row()?.DataContext is ThreadRow fresh && fresh.SnoozedUntil == d1 &&
                fresh.SnoozeWakeClaim is { Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } } next &&
                !ReferenceEquals(next, originalClaim),
                "first stale physical Wake refreshes the mounted owner for a subsequent explicit action");
            Require(State() == (normal with { SnoozedUntil = d1 }) && Receipt() == renewed && Clears() == 0 &&
                vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)),
                "first stale physical click cannot clear the identical-looking peer D1 or consume its new receipt");
            Console.WriteLine("Native auto-settle snooze Wake ABA guard: actual peer D1/D2/D1, stale physical click writes zero clears, mounted observation refreshed.");

            var freshRow = Row()!;
            var secondWake = HoverWake(freshRow);
            Require(secondWake.DataContext is ThreadRow actual &&
                ReferenceEquals(actual, freshRow.DataContext) &&
                !ReferenceEquals(actual.SnoozeWakeClaim, originalClaim),
                "second physical action belongs to the fresh mounted observation, not the retired D1");
            var before = DateTimeOffset.UtcNow;
            Press(secondWake);
            WaitFor(() => State() == normal && Row() is null &&
                !vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)),
                "second fresh physical Wake succeeds and removes only the target from Snoozed");
            var after = DateTimeOffset.UtcNow;
            var woken = Receipt();
            Require(woken.State == 1 && woken.Generation == renewed.Generation &&
                woken.Deadline is null && woken.Wake is not null && Clears() == 1,
                "exact renewed generation owns the single durable wake, not first or middle receipt");
            var wakeAt = DateTimeOffset.ParseExact(woken.Wake!, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);
            Require(wakeAt.Offset == TimeSpan.Zero && wakeAt >= before && wakeAt <= after &&
                wakeAt > owner.LastActivityAt, "only second physical click establishes the new inactivity anchor");

            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
            Require(Sweep(wakeAt.AddDays(1).AddTicks(-1)) == 0 && !State().IsSettled &&
                Sweep(wakeAt.AddDays(1)) == 0 && !State().IsSettled,
                "actual desktop sweep observes the refreshed strict wake boundary");
            Require(Sweep(wakeAt.AddDays(1).AddTicks(1)) == 1 && State().IsSettled &&
                State().SettledAt == wakeAt &&
                vm.SettledThreads.Any(row => row.Thread.ThreadId == target.ThreadId),
                "actual desktop settles once after the new wake anchor, with its exact stamp");
            Require(Sweep(wakeAt.AddDays(2)) == 0 && Clears() == 1 &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft &&
                peer.ReadThreadUiStates()[foreground.ThreadId] == normal &&
                peer.ReadComposerQueue().Count == 0 && peer.ListThreads().Sum(thread => thread.Turns.Count) == 1 &&
                !File.Exists(path + ".schedules.db"),
                "no duplicate wake or settlement, foreground owner/draft and inert completion preserved");
            Console.WriteLine("Native auto-settle snooze Wake ABA :313 accepted: actual same-deadline peer reschedule, stale click denied, fresh click exactly once, exact durable wake anchor.");

            Button? Row() => shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == target.ThreadId);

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

        ThreadUiState State() => peer.ReadThreadUiStates()[target.ThreadId];

        void PeerSnooze(DateTimeOffset deadline)
        {
            var exact = peer.GetThread(target.ThreadId)!;
            var captured = new SidebarSnoozeTarget(exact.ThreadId, exact.ProjectId,
                exact.Status, exact.LastActivityAt, State());
            Require(peer.SnoozeSidebarThreads([captured], deadline).Count == 1,
                "independent actual product snooze CAS accepted");
        }

        (int State, string Generation, string? Deadline, string? Wake) Receipt()
        {
            using var select = audit.CreateCommand();
            select.CommandText = """
                SELECT state,generation,pending_deadline,last_wake_utc
                    FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;
                """;
            select.Parameters.AddWithValue("$id", target.ThreadId);
            using var rows = select.ExecuteReader();
            Require(rows.Read(), "exact synthetic owner has a durable observation receipt");
            var receipt = (rows.GetInt32(0), rows.GetString(1),
                rows.IsDBNull(2) ? null : rows.GetString(2), rows.IsDBNull(3) ? null : rows.GetString(3));
            Require(!rows.Read(), "one observation receipt per synthetic owner");
            return receipt;
        }

        int Clears()
        {
            using var count = audit.CreateCommand();
            count.CommandText = "SELECT count(*) FROM fixture_wake_clears WHERE thread_id=$id;";
            count.Parameters.AddWithValue("$id", target.ThreadId);
            return Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        int Sweep(DateTimeOffset now)
        {
            var count = 0;
            for (var i = 0; i < 8; i++) count += vm.RunLocalAutoSettleSweep(now);
            return count;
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

        static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    }
}
