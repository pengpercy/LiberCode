using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarSnoozedUnpinUndo()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-snoozed-unpin-undo";
        const string draft = "Unrelated foreground draft.";
        using var root = new TempInspectorFindDirectory();
        var db = Path.Combine(root.Root.FullName, "fixture.db");
        using var owner = new SqliteOrchestrationEngine(db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        owner.WriteSetting("project.location:" + project, root.Root.FullName);
        owner.WriteSetting("providers.enableUpdateChecks", "false");
        owner.WriteSetting("providers.configured", "[]");
        var thread = owner.CreateThread(project, "Fixture", "Parked pinned target", Selection);
        var neighbor = owner.CreateThread(project, "Fixture", "Selected neighbor", Selection);
        owner.WriteComposerDraft(neighbor.ThreadId, draft);
        var deadline = DateTimeOffset.UtcNow.AddDays(2);
        var before = new ThreadUiState(true, false, false, deadline, false, 17, null, null);
        owner.WriteThreadUiStates([new(thread.ThreadId, before)]);
        var vm = new MainWindowViewModel(owner)
        {
            IsSidebarOpen = true, IsSnoozedSectionOpen = true, ActiveThread = owner.GetThread(neighbor.ThreadId)
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate(); Pump(100);
            Require(peer.ReadThreadUiStates()[thread.ThreadId] == before && deadline > DateTimeOffset.UtcNow,
                "fixture starts with an exact durable pin rank and live snooze");
            Unpin();
            var after = before with { IsPinned = false };
            Require(peer.ReadThreadUiStates()[thread.ThreadId] == after && ForegroundUnchanged(),
                "actual parked-row Unpin persisted the unpin only, preserving the original live snooze, rank and foreground draft");
            WaitFor(() => UndoButton() is { Command: not null, CommandParameter: string, IsEffectivelyEnabled: true },
                "native snoozed unpin undo red: actual parked-row Unpin offers an owned Undo after durable unpin");
            var first = UndoButton()!;
            var firstCommand = first.Command!;
            var firstToken = first.CommandParameter;
            Click(window, first);
            WaitFor(() => peer.ReadThreadUiStates()[thread.ThreadId] == before && UndoButton() is null,
                "real Undo restores the exact original pin rank and keeps the still-live snooze");
            firstCommand.Execute(firstToken);
            Require(peer.ReadThreadUiStates()[thread.ThreadId] == before && ForegroundUnchanged(),
                "the consumed offer cannot replay or change the independent foreground draft");

            Unpin();
            WaitFor(() => UndoButton() is { Command: not null, CommandParameter: string, IsEffectivelyEnabled: true },
                "second actual parked-row Unpin provides a new notice");
            var second = UndoButton()!;
            Require(!Equals(second.CommandParameter, firstToken), "each exact owned Unpin acquires a different notice token");
            firstCommand.Execute(firstToken);
            Require(peer.ReadThreadUiStates()[thread.ThreadId] == after && ReferenceEquals(UndoButton(), second),
                "a stale old token cannot undo or clear the new offer");
            var changed = after with { SnoozedUntil = deadline.AddDays(1) };
            peer.WriteThreadUiStates([new(thread.ThreadId, changed)]);
            Click(window, second);
            WaitFor(() => UndoButton() is null, "a now-stale notice is retired");
            Require(peer.ReadThreadUiStates()[thread.ThreadId] == changed && ForegroundUnchanged(),
                "physical stale Undo leaves the independent peer reschedule untouched");
            Console.WriteLine("Native snoozed Unpin Undo accepted: real menu and one-shot exact rank/deadline restore, stale peer reschedule safe.");

            bool ForegroundUnchanged() => vm.ActiveThread?.ThreadId == neighbor.ThreadId &&
                peer.ReadComposerDraft(neighbor.ThreadId) == draft &&
                peer.GetThread(thread.ThreadId) is { Turns.Count: 0 } && peer.ReadComposerQueue().Count == 0;

            Button? UndoButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SidebarUndoUnpin" && button.IsEffectivelyVisible && button.Bounds is { Width: > 0, Height: > 0 });

            void Unpin()
            {
                Button? parked = null;
                var shelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
                WaitFor(() => (parked = shelf.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.Classes.Contains("threadRow") && button.IsEffectivelyVisible &&
                    button.Bounds is { Width: > 0, Height: > 0 } &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId &&
                    row.Thread.IsPinned && row.SnoozedUntil == deadline)) is not null,
                    "exact pinned and snoozed row is actually mounted in the parked shelf");
                var point = Center(parked!, window);
                window.MouseMove(point);
                var hit = window.InputHitTest(point) as Visual;
                Require(hit is not null && (ReferenceEquals(hit, parked) || parked!.IsVisualAncestorOf(hit)),
                    "the physical context gesture hits the exact parked row");
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                MenuItem? unpin = null;
                WaitFor(() => (unpin = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                    .SingleOrDefault(menu => menu.IsOpen)?.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => item.Header is "取消置顶" or "Unpin")) is { Bounds.Height: > 0 },
                    "the actual parked row context menu exposes Unpin");
                var action = unpin!;
                var popup = TopLevel.GetTopLevel(action) ?? throw new InvalidOperationException("No native parked-row popup.");
                var at = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Unpin has no popup hit point.");
                popup.MouseMove(at); popup.MouseDown(at, MouseButton.Left); popup.MouseUp(at, MouseButton.Left);
                WaitFor(() => peer.ReadThreadUiStates()[thread.ThreadId].IsPinned == false,
                    "physical Unpin updates the exact parked thread durably");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
