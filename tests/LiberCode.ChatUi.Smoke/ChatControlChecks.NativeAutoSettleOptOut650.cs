using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Orchestrator.control-reads.test.ts:650 lines 674–685:
    // explicit per-thread false/true metadata toggles and readback, native slice only.
    // The stale-menu extension prevents a whole sidebar-state write from erasing peer metadata.
    internal static void NativeAutoSettleOptOut650()
    {
        const string draft = "Independent foreground draft.";
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "fixture.db");
        var project = Guid.NewGuid().ToString("N");
        using var store = new SqliteOrchestrationEngine(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "actual synthetic ordinary local project");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("providers.enableUpdateChecks", "false");
        Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled,
            "policy absent and off prior to explicit opt-in");
        Require(AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out var enabled) &&
            store.TryWriteAutoSettlePolicy(null, enabled.Serialize()!), "explicit one-day enrollment");
        var policyRaw = enabled.Serialize()!;
        var target = store.CreateThread(project, "Fixture", "Opt out control", Selection);
        store.AppendTurn(target.ThreadId, "Inert prompt.", "Inert answer.", Selection);
        var stale = store.CreateThread(project, "Fixture", "Stale opt out peer", Selection);
        var eligible = store.CreateThread(project, "Fixture", "Untouched eligible control", Selection);
        var foreground = store.CreateThread(project, "Fixture", "Foreground", Selection);
        store.WriteComposerDraft(foreground.ThreadId, draft);
        var normal = new ThreadUiState(false, false, false, null, true, null, null, null);
        var targetNormal = normal with { SortIndex = 2, Branch = "first branch" };
        var staleNormal = normal with { SortIndex = 5, Branch = "old peer branch" };
        store.WriteThreadUiStates([
            KeyValuePair.Create(target.ThreadId, targetNormal),
            KeyValuePair.Create(stale.ThreadId, staleNormal),
            KeyValuePair.Create(eligible.ThreadId, normal),
            KeyValuePair.Create(foreground.ThreadId, normal)
        ]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        using var audit = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        audit.Open();
        using (var setup = audit.CreateCommand())
        {
            setup.CommandText = """
                CREATE TABLE fixture_optout_updates(thread_id TEXT NOT NULL);
                CREATE TRIGGER fixture_optout_update AFTER UPDATE ON thread_ui_state
                    BEGIN INSERT INTO fixture_optout_updates VALUES(NEW.thread_id); END;
                """;
            setup.ExecuteNonQuery();
        }

        MainWindowViewModel? vm = null;
        WorkspaceSidebar? sidebar = null;
        Window? window = null;
        try
        {
            Mount(store);
            var firstView = vm!;
            var beforeDisable = Updates(target.ThreadId);
            var (disableMenu, disableItem) = OpenChoice(target.ThreadId, enable: false);
            ClickChoice(disableMenu, disableItem);
            WaitFor(() => State(target.ThreadId) == (targetNormal with { AutoSettleEnabled = false }) &&
                !firstView.AutoSettleEnabled(Thread(target.ThreadId)),
                "actual menu opt-out persists and projects exactly the target");
            Require(Updates(target.ThreadId) == beforeDisable + 1 && Policy() == policyRaw,
                "one exact opt-out UI-state write; global explicit policy unchanged");
            Retire();

            Mount(peer);
            var secondView = vm!;
            Require(!secondView.AutoSettleEnabled(Thread(target.ThreadId)) &&
                State(target.ThreadId) == (targetNormal with { AutoSettleEnabled = false }),
                "reopened actual sidebar restores per-thread opt-out");
            var beforeEnable = Updates(target.ThreadId);
            var (enableMenu, enableItem) = OpenChoice(target.ThreadId, enable: true);
            ClickChoice(enableMenu, enableItem);
            WaitFor(() => State(target.ThreadId) == targetNormal && secondView.AutoSettleEnabled(Thread(target.ThreadId)),
                "actual menu follow-setting click restores per-thread preference");
            Require(Updates(target.ThreadId) == beforeEnable + 1 && Policy() == policyRaw,
                "one exact re-enable UI-state write; global explicit policy unchanged");
            Console.WriteLine("Native per-thread auto-settle :650 preflight: real mounted Disable, reopen, Enable; exact metadata readback, two single writes and unchanged global opt-in.");

            // Capture the actual current owner in a physical menu before peer changes.
            var (staleMenu, staleItem) = OpenChoice(stale.ThreadId, enable: false);
            var captured = Row(stale.ThreadId).DataContext;
            var peerState = staleNormal with
            {
                SortIndex = 90, Branch = "new peer branch",
                SnoozedUntil = DateTimeOffset.UtcNow.AddHours(2)
            };
            var beforePeer = Updates(stale.ThreadId);
            // Genuine peer update to the same owner in its independently opened store.
            store.WriteThreadUiStates([KeyValuePair.Create(stale.ThreadId, peerState)]);
            Require(State(stale.ThreadId) == peerState && Updates(stale.ThreadId) == beforePeer + 1 &&
                ReferenceEquals(Row(stale.ThreadId).DataContext, captured) && staleMenu.IsOpen,
                "same-owner peer metadata changed after real menu captured its old state");
            var peerWrites = Updates(stale.ThreadId);
            Console.WriteLine("Native per-thread auto-settle stale menu preflight: actual old menu held open, independent same-owner rank/branch/deadline peer update committed once.");
            ClickChoice(staleMenu, staleItem);
            // Expected old red: whole-state lifecycle writer clears newer peer deadline,
            // rank and branch while setting opt-out; the narrow CAS must refuse this.
            Require(State(stale.ThreadId) == peerState && Updates(stale.ThreadId) == peerWrites,
                "stale per-thread auto-settle menu must not overwrite peer rank, branch or deadline");
            Require(Policy() == policyRaw && State(target.ThreadId) == targetNormal &&
                State(foreground.ThreadId) == normal && peer.ReadComposerDraft(foreground.ThreadId) == draft,
                "stale metadata action does not affect global policy or other owners");
            Console.WriteLine("Native per-thread auto-settle stale menu guard: exact peer rank/branch/deadline preserved, stale click writes zero.");

            // A trusted same-owner read is a projection refresh only. Prove
            // this exact mounted desktop sees the new peer deadline/branch
            // and still has the old preference, without another durable write.
            WaitFor(() => secondView.IsSnoozed(Thread(stale.ThreadId)) &&
                secondView.AutoSettleEnabled(Thread(stale.ThreadId)) &&
                secondView.SnoozedThreads.Any(row => row.Thread.ThreadId == stale.ThreadId &&
                    row.SnoozedUntil == peerState.SnoozedUntil && row.Branch == peerState.Branch &&
                    row.SnoozeWakeClaim is { State: { } observed } && observed == peerState),
                "same mounted desktop refreshes exact peer deadline, branch, rank and unchanged preference after stale denial");
            Require(State(stale.ThreadId) == peerState && Updates(stale.ThreadId) == peerWrites && Policy() == policyRaw,
                "fresh projection acquired no mutation or lifecycle authority");
            Console.WriteLine("Native per-thread auto-settle read-only refresh: same mounted owner sees peer rank/branch/deadline, preference unchanged, zero extra writes.");
            var header = sidebar!.FindControl<ToggleButton>("SnoozedShelfHeader")!;
            if (!secondView.IsSnoozedSectionOpen) ClickRow(header);
            var freshRow = Row(stale.ThreadId);
            Require(!ReferenceEquals(freshRow.DataContext, captured) &&
                freshRow.DataContext is ThreadRow visible && visible.SnoozedUntil == peerState.SnoozedUntil &&
                visible.Branch == peerState.Branch &&
                visible.SnoozeWakeClaim is { State: { } currentState } && currentState == peerState,
                "subsequent actual physical menu belongs to newly observed mounted snoozed owner");
            var (freshMenu, freshItem) = OpenChoice(stale.ThreadId, enable: false);
            ClickChoice(freshMenu, freshItem);
            WaitFor(() => State(stale.ThreadId) == (peerState with { AutoSettleEnabled = false }) &&
                !secondView.AutoSettleEnabled(Thread(stale.ThreadId)),
                "fresh explicit opt-out only changes preference of exact snoozed owner");
            Require(Updates(stale.ThreadId) == peerWrites + 1 && Policy() == policyRaw,
                "successful fresh opt-out updates the exact preference once, preserves peer placement");
            // Local safety scope: per-thread re-enable is not a new global
            // enrollment and does not erase the conservative touched receipt.
            secondView.StartLocalScheduledTasks();
            secondView.StartLocalAutoSettle();
            var now = DateTimeOffset.UtcNow.AddDays(2);
            var applied = 0;
            for (var i = 0; i < 8; i++) applied += secondView.RunLocalAutoSettleSweep(now);
            Require(applied == 1 && State(eligible.ThreadId).IsSettled &&
                !State(target.ThreadId).IsSettled && State(target.ThreadId).AutoSettleEnabled &&
                !State(stale.ThreadId).IsSettled && !State(stale.ThreadId).AutoSettleEnabled &&
                secondView.SettledThreads.Any(row => row.Thread.ThreadId == eligible.ThreadId) &&
                State(foreground.ThreadId) == normal && Policy() == policyRaw &&
                secondView.ActiveThread?.ThreadId == foreground.ThreadId && secondView.ComposerText == draft &&
                peer.ReadComposerDraft(foreground.ThreadId) == draft &&
                peer.ReadComposerQueue().Count == 0 && peer.ListThreads().Sum(thread => thread.Turns.Count) == 1 &&
                !File.Exists(path + ".schedules.db"),
                "untouched control settles; per-thread toggled, opted-out and foreground owners remain protected without new authority");
            Console.WriteLine("Native per-thread auto-settle :650 accepted: actual Disable/reopen/Enable, stale menu denied, same-window fresh opt-out preserves peer metadata, untouched control alone settles.");
        }
        finally { Retire(); }

        ThreadUiState State(string id) => peer.ReadThreadUiStates()[id];
        string? Policy() => peer.ReadSetting(AutoSettlePolicy.SettingKey);
        int Updates(string id)
        {
            using var count = audit.CreateCommand();
            count.CommandText = "SELECT count(*) FROM fixture_optout_updates WHERE thread_id=$id;";
            count.Parameters.AddWithValue("$id", id);
            return Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        LiberCode.Contracts.ThreadRecord Thread(string id) =>
            vm!.Threads.Single(thread => thread.ThreadId == id);

        void Mount(SqliteOrchestrationEngine engine)
        {
            var workspace = new MainWindowViewModel(engine)
            { IsSidebarOpen = true, ActiveThread = engine.GetThread(foreground.ThreadId) };
            var mountedSidebar = new WorkspaceSidebar { DataContext = workspace };
            var mountedWindow = new Window { Width = 510, Height = 850, Content = mountedSidebar };
            vm = workspace;
            sidebar = mountedSidebar;
            window = mountedWindow;
            mountedWindow.Show(); mountedWindow.Activate();
            WaitFor(() => mountedWindow.IsActive && workspace.ActiveThread?.ThreadId == foreground.ThreadId &&
                workspace.ComposerText == draft && workspace.Providers.Count == 0,
                "actual mounted foreground restored independently");
        }

        void Retire()
        {
            if (vm is { } current)
            {
                current.StopLocalAutoSettle();
                current.StopLocalScheduledTasks();
                current.CloseOrchestration();
            }
            window?.Close();
            vm = null;
            sidebar = null;
            window = null;
            Pump(80);
        }

        Button Row(string id)
        {
            Button? result = null;
            WaitFor(() => (result = sidebar!.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id)) is not null,
                "exact ordinary native row mounted");
            return result!;
        }

        (ContextMenu Menu, MenuItem Choice) OpenChoice(string id, bool enable)
        {
            var row = Row(id);
            var hostWindow = window!;
            row.BringIntoView();
            WaitFor(() => Hit(row, hostWindow), "exact native row owns physical right-click point");
            var point = Center(row, hostWindow);
            hostWindow.MouseMove(point);
            hostWindow.MouseDown(point, MouseButton.Right);
            hostWindow.MouseUp(point, MouseButton.Right);
            ContextMenu? menu = null;
            WaitFor(() => (menu = hostWindow.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                .SingleOrDefault(candidate => candidate.IsOpen)) is not null,
                "actual physical right-click opens native context menu");
            var auto = menu!.Items.OfType<MenuItem>().Single(item => item.Header is "自动收尾" or "Auto-settle");
            WaitFor(() => auto.IsAttachedToVisualTree() && auto.IsEffectivelyVisible &&
                auto.IsEffectivelyEnabled && auto.Bounds.Width > 0, "actual Auto-settle submenu is mounted");
            var host = TopLevel.GetTopLevel(auto)!;
            Require(auto.Focus(), "actual Auto-settle submenu receives focus");
            host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            host.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            var follow = auto.Items.OfType<MenuItem>().Single(item => item.Header is "启用" or "Enable");
            var never = auto.Items.OfType<MenuItem>().Single(item => item.Header is "停用" or "Disable");
            var choice = enable ? follow : never;
            var other = enable ? never : follow;
            WaitFor(() => auto.IsSubMenuOpen && choice.IsAttachedToVisualTree() &&
                choice.IsEffectivelyVisible && choice.IsEffectivelyEnabled && !other.IsEffectivelyEnabled &&
                choice.Bounds.Width > 0 && choice.Bounds.Height > 0,
                "actual submenu displays exact enabled preference direction");
            return (menu!, choice);
        }

        void ClickChoice(ContextMenu menu, MenuItem item)
        {
            TopLevel? popup = null;
            Point point = default;
            WaitFor(() => menu.IsOpen && item.IsAttachedToVisualTree() && item.IsEffectivelyVisible &&
                item.IsEffectivelyEnabled && item.Bounds.Width > 0 && item.Bounds.Height > 0 &&
                (popup = TopLevel.GetTopLevel(item)) is not null &&
                item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup) is { } local &&
                popup.InputHitTest(point = local) is Visual hit && (hit == item || item.IsVisualAncestorOf(hit)),
                "exact submenu item owns actual native popup click");
            var host = popup!;
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            WaitFor(() => !menu.IsOpen, "actual menu commits explicit choice and closes");
        }

        void ClickRow(Button control)
        {
            var hostWindow = window!;
            control.BringIntoView();
            WaitFor(() => Hit(control, hostWindow), "exact native control owns actual hit");
            var point = Center(control, hostWindow);
            hostWindow.MouseMove(point);
            hostWindow.MouseDown(point, MouseButton.Left);
            hostWindow.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        static bool Hit(Control control, TopLevel host) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host) is { } point &&
            host.InputHitTest(point) is Visual hit && (hit == control || control.IsVisualAncestorOf(hit));
    }
}
