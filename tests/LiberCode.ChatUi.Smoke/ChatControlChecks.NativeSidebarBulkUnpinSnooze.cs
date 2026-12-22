using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // useThreadListActions.test.ts:747, overlapping members after actual native writes.
    internal static void NativeSidebarBulkUnpinSnooze()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-bulk-unpin-snooze";
        const string draft = "Keep the unrelated foreground draft.";
        using var root = new TempInspectorFindDirectory();
        var db = Path.Combine(root.Root.FullName, "fixture.db");
        using var owner = new SqliteOrchestrationEngine(db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        owner.WriteSetting("project.location:" + project, root.Root.FullName);
        owner.WriteSetting("providers.configured", "[]");
        owner.WriteSetting("providers.enableUpdateChecks", "false");
        var first = owner.CreateThread(project, "Fixture", "First pin", Selection);
        var second = owner.CreateThread(project, "Fixture", "Second pin", Selection);
        var fresh = owner.CreateThread(project, "Fixture", "Unpinned snooze partner", Selection);
        var neighbor = owner.CreateThread(project, "Fixture", "Unselected foreground", Selection);
        owner.WriteComposerDraft(neighbor.ThreadId, draft);
        var firstState = new ThreadUiState(true, false, false, null, false, 4, null, null);
        var secondState = firstState with { SortIndex = 19 };
        var neighborState = firstState with { SortIndex = 11 };
        owner.WriteThreadUiStates([new(first.ThreadId, firstState), new(second.ThreadId, secondState), new(neighbor.ThreadId, neighborState)]);

        var vm = new MainWindowViewModel(owner) { IsSidebarOpen = true, IsSnoozedSectionOpen = true, ActiveThread = owner.GetThread(neighbor.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 430, Height = 850 };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && Row(first.ThreadId) is not null && Row(second.ThreadId) is not null &&
                Row(fresh.ThreadId) is not null && Row(neighbor.ThreadId) is not null,
                "ranked pins, fresh snooze partner and unrelated foreground are actually mounted");
            var before = peer.ReadThreadUiStates();
            Require(before[first.ThreadId] == firstState && before[second.ThreadId] == secondState &&
                before[neighbor.ThreadId] == neighborState && !before.ContainsKey(fresh.ThreadId) && ForegroundUnchanged(),
                "fixture begins with precise durable pin ranks and a truly unpinned other row");

            MarkPair(first.ThreadId, second.ThreadId);
            var unpin = OpenMenu(second.ThreadId).Items.OfType<MenuItem>().Single(item => item.Name == "SidebarBulkUnpin");
            Hit(unpin);
            WaitFor(() =>
            {
                var rows = peer.ReadThreadUiStates();
                return rows[first.ThreadId] == (firstState with { IsPinned = false }) &&
                    rows[second.ThreadId] == (secondState with { IsPinned = false }) &&
                    Undo() is { IsEffectivelyEnabled: true } && !vm.IsBatchSelection;
            }, "actual native bulk Unpin creates one offer and durably unpins exactly the first two rows");
            var original = Undo()!;
            var originalCommand = original.Command!;
            var token = original.CommandParameter;
            var offeredAt = OfferedAt();
            Require(token is not null && offeredAt is long && ForegroundUnchanged(),
                "the native grouped offer owns a token and monotonic lifetime without switching the editor");

            MarkPair(first.ThreadId, fresh.ThreadId);
            var menu = OpenMenu(fresh.ThreadId);
            var snooze = menu.Items.OfType<MenuItem>().Single(item => item.Header is "暂缓" or "Snooze");
            Require(snooze.IsEnabled && snooze.HasSubMenu, "the actual marked pair has the Snooze preset submenu");
            snooze.IsSubMenuOpen = true;
            var hour = snooze.Items.OfType<MenuItem>().Single(item => item.Header is "1 小时" or "1 hour");
            WaitFor(() => menu.IsOpen && snooze.IsSubMenuOpen && hour.IsEffectivelyVisible &&
                hour.Bounds is { Width: > 0, Height: > 0 }, "the exact nested one-hour preset is mounted and visible");
            var activated = 0;
            hour.Click += (_, _) => activated++;
            // Exercise the real owned menu item's routed Click, as the existing
            // NativeSidebarBulkSnooze suite does. This is not a physical
            // nested-popup input test; row selection and Unpin remain physical.
            menu.Close();
            hour.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(activated == 1, "the mounted owned one-hour preset receives one routed Click");

            WaitFor(() =>
            {
                var rows = peer.ReadThreadUiStates();
                return rows.TryGetValue(fresh.ThreadId, out var partner) &&
                    rows[first.ThreadId].SnoozedUntil is { } wake && wake > DateTimeOffset.UtcNow &&
                    partner.SnoozedUntil == wake;
            }, "actual nested preset commits one shared live Snooze deadline for the overlapping row and fresh partner");
            var applied = peer.ReadThreadUiStates();
            var deadline = applied[first.ThreadId].SnoozedUntil;
            var expectedFirst = firstState with { IsPinned = false, SnoozedUntil = deadline };
            var expectedFresh = new ThreadUiState(false, false, false, deadline, true, null, null, null);
            Require(applied[first.ThreadId] == expectedFirst && applied[fresh.ThreadId] == expectedFresh &&
                applied[second.ThreadId] == (secondState with { IsPinned = false }) &&
                applied[neighbor.ThreadId] == neighborState && ForegroundUnchanged(),
                "durable Snooze alters only the exact two selected rows and preserves rank and unrelated owner");
            Pump(80);
            Require(Undo() is { IsEffectivelyEnabled: true } live &&
                Equals(token, live.CommandParameter) && Equals(offeredAt, OfferedAt()),
                "the original offer is still mounted and has not expired after the real Snooze action");
            Require(sidebar.FindControl<TextBlock>("SidebarBulkUnpinNotice")?.Text is
                    "可恢复置顶 1 个会话" or "Undo available for 1 unpinned conversation",
                "native bulk overlap old red: successful Snooze immediately removes only its overlapping row from visible Unpin Undo");
            var narrowed = Undo()!;
            Require(Equals(token, narrowed.CommandParameter) && Equals(offeredAt, OfferedAt()) &&
                sidebar.FindControl<Button>("SidebarUndoBulkSnooze") is { IsEffectivelyVisible: true } && ForegroundUnchanged(),
                "narrowing preserves the original Undo token and lifetime and the separate Snooze offer");
            Click(window, narrowed);
            WaitFor(() => AppliedOnlyToSecond() && Undo() is null,
                "physical Undo restores only the unrelated second pin to its exact original rank");
            originalCommand.Execute(token);
            Require(AppliedOnlyToSecond() && Undo() is null && ForegroundUnchanged(),
                "one consumed token cannot restore the snoozed row, the snooze partner, or the unrelated editor");

            bool AppliedOnlyToSecond()
            {
                var rows = peer.ReadThreadUiStates();
                return rows[first.ThreadId] == expectedFirst && rows[fresh.ThreadId] == expectedFresh &&
                    rows[second.ThreadId] == secondState && rows[neighbor.ThreadId] == neighborState;
            }

            bool ForegroundUnchanged() => vm.ActiveThread?.ThreadId == neighbor.ThreadId &&
                peer.ReadComposerDraft(neighbor.ThreadId) == draft && peer.ReadComposerQueue().Count == 0 &&
                peer.ListThreads().All(thread => thread.Turns.Count == 0);

            object? OfferedAt()
            {
                var offer = typeof(MainWindowViewModel).GetField("_sidebarBulkUnpin", hidden)!.GetValue(vm);
                return offer?.GetType().GetProperty("OfferedAt")!.GetValue(offer);
            }

            Button? Undo() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "UndoSidebarBulkUnpin" && button.IsEffectivelyVisible && button.Bounds.Height > 0);

            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds is { Width: > 0, Height: > 0 } &&
                button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);

            void MarkPair(string a, string b)
            {
                Mark(a); Mark(b);
                if (vm.SelectedThreads.Any(thread => thread.ThreadId == neighbor.ThreadId)) Mark(neighbor.ThreadId);
                Require(vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet().SetEquals([a, b]),
                    "real modifier presses select precisely the intended pair");
            }

            void Mark(string id)
            {
                var point = Center(Row(id)!, window);
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.MouseDown(point, MouseButton.Left, modifier);
                window.MouseUp(point, MouseButton.Left, modifier);
                Pump(75);
            }

            ContextMenu OpenMenu(string id)
            {
                var point = Center(Row(id)!, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? open = null;
                WaitFor(() => (open = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(menu => menu.IsOpen)) is not null, "real marked-row context menu opens");
                return open!;
            }

            static void Hit(MenuItem action)
            {
                WaitFor(() => action.IsEffectivelyVisible && action.Bounds is { Width: > 0, Height: > 0 },
                    "the actual native menu command is laid out");
                var popup = TopLevel.GetTopLevel(action) ?? throw new InvalidOperationException("No native popup.");
                var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Menu item has no native popup hit point.");
                popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
