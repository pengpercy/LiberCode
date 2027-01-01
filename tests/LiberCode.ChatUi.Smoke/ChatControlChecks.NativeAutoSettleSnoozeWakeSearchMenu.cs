using System.Globalization;
using Avalonia;
using Avalonia.Controls;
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
    // Supplementary native context-menu/search owner-generation guard.
    // Positive-only unless a genuine old failure is observed.
    internal static void NativeAutoSettleSnoozeWakeSearchMenu()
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
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var results = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
            Require(search.Focus(), "actual native search field receives focus");
            search.Text = "Same-deadline Wake";
            WaitFor(() => !vm.IsSearchingMessages && Row() is not null,
                "actual title search mounts the snoozed owner");
            var captured = Row()!;
            var originalSearch = (SidebarSearchRow)captured.DataContext!;
            var original = originalSearch.Row;
            Require(originalSearch.IsHighlighted, "actual only title result starts highlighted");
            var originalClaim = original.SnoozeWakeClaim;
            // Search rows use ToThreadRow directly, unlike the Snoozed shelf
            // which adds the visible deadline in its separate projection.
            // The actual context action owns the exact captured claim.
            Require(originalClaim?.Deadline == d1 &&
                originalClaim.Observation is { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } &&
                State().SnoozedUntil == d1 && vm.IsSnoozed(original.Thread),
                "actual search row captures the original D1 witness");
            Console.WriteLine($"Native snooze Wake search claim preflight: shelf-only deadline absent={original.SnoozedUntil is null}; exact tracked claim D1 and durable snooze confirmed.");
            var (firstMenu, firstWake) = OpenWakeMenu(captured);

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
                ReferenceEquals(((SidebarSearchRow)Row()!.DataContext!).Row.SnoozeWakeClaim, originalClaim) &&
                firstMenu.IsOpen && firstWake.IsAttachedToVisualTree(),
                "same visible D1 is a different persisted generation; old physical action still owns only the first claim");

            PressMenu(firstMenu, firstWake);
            WaitFor(() => Row()?.DataContext is SidebarSearchRow fresh &&
                fresh.Row.SnoozeWakeClaim is { Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked, Witness: not null } } next &&
                next.Deadline == d1 && !ReferenceEquals(next, originalClaim),
                "first stale physical menu Wake refreshes the mounted owner for a subsequent explicit action");
            Require(State() == (normal with { SnoozedUntil = d1 }) && Receipt() == renewed && Clears() == 0 &&
                vm.IsSnoozed(vm.Threads.Single(thread => thread.ThreadId == target.ThreadId)),
                "first stale physical click cannot clear the identical-looking peer D1 or consume its new receipt");
            Console.WriteLine("Native snooze Wake search menu ABA guard: actual peer D1/D2/D1, stale physical click writes zero clears, mounted observation refreshed.");

            var freshRow = Row()!;
            var (secondMenu, secondWake) = OpenWakeMenu(freshRow);
            Require(freshRow.DataContext is SidebarSearchRow actual &&
                !ReferenceEquals(actual.Row.SnoozeWakeClaim, originalClaim) &&
                actual.Query.LiteralQuery == originalSearch.Query.LiteralQuery && actual.IsHighlighted,
                "second physical action belongs to the fresh mounted observation, not the retired D1");
            var before = DateTimeOffset.UtcNow;
            PressMenu(secondMenu, secondWake);
            WaitFor(() => State() == normal && Row()?.DataContext is SidebarSearchRow awake &&
                awake.Row.SnoozeWakeClaim is null &&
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

            Require(search.Text == "Same-deadline Wake" && Row()?.DataContext is SidebarSearchRow awakeResult &&
                awakeResult.Query.LiteralQuery == originalSearch.Query.LiteralQuery && awakeResult.IsHighlighted &&
                vm.ActiveThread?.ThreadId == foreground.ThreadId && vm.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft &&
                peer.ReadThreadUiStates()[foreground.ThreadId] == normal &&
                peer.ReadComposerQueue().Count == 0 && peer.ListThreads().Sum(thread => thread.Turns.Count) == 1,
                "search/query/highlight and unrelated active draft remain intact");
            Console.WriteLine("Native snooze Wake context-menu search ABA accepted: actual old menu denied, fresh menu exactly once.");

            Button? Row() => results.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("searchResult") &&
                button.DataContext is SidebarSearchRow row && row.Row.Thread.ThreadId == target.ThreadId);

            (ContextMenu Menu, MenuItem Wake) OpenWakeMenu(Button row)
            {
                row.BringIntoView();
                WaitFor(() => Hit(row), "actual native search row owns its context-menu pointer target");
                var point = Center(row, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen)) is not null,
                    "actual physical right-click opens native search context menu");
                var wake = menu!.Items.OfType<MenuItem>().Single(item => item.Name == "SidebarWakeThread");
                WaitFor(() => wake.IsAttachedToVisualTree() && wake.IsEffectivelyVisible && wake.IsEffectivelyEnabled &&
                    wake.Bounds.Width > 0 && wake.Bounds.Height > 0, "native menu Wake is mounted and enabled");
                return (menu, wake);
            }

            void PressMenu(ContextMenu menu, MenuItem wake)
            {
                TopLevel? popup = null;
                Point center = default;
                WaitFor(() => menu.IsOpen && wake.IsAttachedToVisualTree() &&
                    wake.IsEffectivelyVisible && wake.IsEffectivelyEnabled &&
                    wake.Bounds.Width > 0 && wake.Bounds.Height > 0 &&
                    (popup = TopLevel.GetTopLevel(wake)) is not null &&
                    wake.TranslatePoint(new Point(wake.Bounds.Width / 2, wake.Bounds.Height / 2), popup) is { } point &&
                    popup.InputHitTest(center = point) is Visual hit &&
                    (hit == wake || wake.IsVisualAncestorOf(hit)),
                    "exact native popup Wake owns its physical click");
                var host = popup!;
                host.MouseMove(center);
                host.MouseDown(center, MouseButton.Left);
                host.MouseUp(center, MouseButton.Left);
                WaitFor(() => !menu.IsOpen, "physical menu click closes native popup");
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

        bool Hit(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2,
            control.Bounds.Height / 2), window) is { } point &&
            window.InputHitTest(point) is Visual hit &&
            (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));

        static string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    }
}
