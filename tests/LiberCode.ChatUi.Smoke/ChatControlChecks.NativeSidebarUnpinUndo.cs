using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarUnpinUndo()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-unpin-undo";
        const string kept = "Neighbor native draft.";
        using var root = new TempInspectorFindDirectory();
        var db = Path.Combine(root.Root.FullName, "fixture.db");
        using var owner = new SqliteOrchestrationEngine(db);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        owner.WriteSetting("project.location:" + project, root.Root.FullName);
        owner.WriteSetting("providers.enableUpdateChecks", "false");
        owner.WriteSetting("providers.configured", "[]");
        var thread = owner.CreateThread(project, "Fixture", "Pinned owner", Selection);
        var other = owner.CreateThread(project, "Fixture", "Selected neighbor", Selection);
        owner.WriteComposerDraft(other.ThreadId, kept);
        var vm = new MainWindowViewModel(owner) { IsSidebarOpen = true, ActiveThread = owner.GetThread(other.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.SetPinned(vm.Threads.Single(row => row.ThreadId == thread.ThreadId), true);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate(); Pump(100);
            var before = peer.ReadThreadUiStates()[thread.ThreadId];
            Require(before.IsPinned, "fixture begins with a real durable explicit pin");
            Unpin();
            var first = UndoButton();
            var oldCommand = first?.Command;
            var firstToken = first?.CommandParameter;
            Pin();
            Unpin();
            var second = UndoButton();
            Require(vm.ActiveThread?.ThreadId == other.ThreadId && peer.ReadComposerDraft(other.ThreadId) == kept &&
                peer.ReadThreadUiStates()[thread.ThreadId] == (before with { IsPinned = false }),
                "real pin→unpin→pin→unpin kept exact owner, rank and independent selected draft");
            Console.WriteLine("Native unpin undo preflight: actual first and second unpin and intervening repin with durable owner.");
            Require(oldCommand is not null && firstToken is string &&
                second is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, CommandParameter: string } &&
                !Equals(firstToken, second.CommandParameter),
                "W1193 red: successive real unpins must offer separate native one-shot undo tokens");
            var latest = second!.CommandParameter;
            var latestCommand = second.Command;
            var dismiss = (ICommand)typeof(MainWindowViewModel).GetProperty("DismissSidebarUnpinUndoCommand")!.GetValue(vm)!;
            oldCommand!.Execute(firstToken);
            dismiss.Execute(firstToken);
            WaitFor(() => UndoButton() is { IsEffectivelyEnabled: true } still && Equals(still.CommandParameter, latest) &&
                peer.ReadThreadUiStates()[thread.ThreadId] == (before with { IsPinned = false }),
                "late undo and finish from the first actual token cannot change the newer receipt or durable state");
            Click(window, UndoButton()!);
            WaitFor(() => peer.ReadThreadUiStates()[thread.ThreadId] == before && UndoButton() is null,
                "physical current Undo restores exact previous pin and retires the notice");
            latestCommand!.Execute(latest);
            dismiss.Execute(latest);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(reopened.ReadThreadUiStates()[thread.ThreadId] == before && reopened.ReadComposerDraft(other.ThreadId) == kept &&
                reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0 &&
                UndoButton() is null,
                "consumed token cannot write again and unrelated conversation is unchanged");
            Console.WriteLine("Native unpin undo accepted: stale undo and finish rejected, current one-shot command restored exact pin.");

            Button? UndoButton() => sidebar.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(x => x.Name == "SidebarUndoUnpin" && x.IsEffectivelyVisible && x.Bounds.Height > 0);
            Button? FindButton(string style) => sidebar.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.Classes.Contains(style) && x.Bounds is { Width: > 0, Height: > 0 } &&
                    x.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);
            void Unpin()
            {
                Button? action = null;
                WaitFor(() => (action = FindButton("unpinAction")) is not null,
                    "real unpin icon belongs to the exact pinned row");
                Click(window, action!);
                WaitFor(() => peer.ReadThreadUiStates()[thread.ThreadId].IsPinned == false,
                    "actual pointer action unpins durably");
            }
            void Pin()
            {
                Button? row = null;
                WaitFor(() => (row = FindButton("threadRow")) is not null, "unbound native row is shown after unpin");
                var point = Center(row!, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                MenuItem? pin = null;
                WaitFor(() => (pin = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                    .SingleOrDefault(m => m.IsOpen)?.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => item.Header is "置顶" or "Pin")) is { Bounds.Height: > 0 },
                    "actual conversation context menu lays out Pin");
                var target = TopLevel.GetTopLevel(pin!) ?? throw new InvalidOperationException("No native popup.");
                var at = pin!.TranslatePoint(new Point(pin.Bounds.Width / 2, pin.Bounds.Height / 2), target)
                    ?? throw new InvalidOperationException("Pin has no popup hit point.");
                target.MouseMove(at); target.MouseDown(at, MouseButton.Left); target.MouseUp(at, MouseButton.Left);
                WaitFor(() => peer.ReadThreadUiStates()[thread.ThreadId].IsPinned == true,
                    "actual context action pins again without changing owner");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
        NativeSidebarBulkUnpinUndo();
        NativeSidebarBulkUnpinSnooze();
    }

    private static void NativeSidebarBulkUnpinUndo()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-sidebar-bulk-unpin";
        const string draft = "Unselected pinned neighbor draft.";
        using var root = new TempInspectorFindDirectory();
        var path = Path.Combine(root.Root.FullName, "bulk-unpin.db");
        using var owner = new SqliteOrchestrationEngine(path);
        owner.WriteSetting("project.location:" + project, root.Root.FullName);
        owner.WriteSetting("providers.enableUpdateChecks", "false");
        owner.WriteSetting("providers.configured", "[]");
        var first = owner.CreateThread(project, "Fixture", "Pinned first", Selection);
        var second = owner.CreateThread(project, "Fixture", "Pinned second", Selection);
        var neighbor = owner.CreateThread(project, "Fixture", "Pinned unselected neighbor", Selection);
        owner.WriteComposerDraft(neighbor.ThreadId, draft);
        var firstState = new ThreadUiState(true, false, false, null, false, 4, null, null);
        var secondState = firstState with { SortIndex = 19 };
        var neighborState = firstState with { SortIndex = 11 };
        owner.WriteThreadUiStates([new(first.ThreadId, firstState), new(second.ThreadId, secondState), new(neighbor.ThreadId, neighborState)]);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var vm = new MainWindowViewModel(owner) { IsSidebarOpen = true, ActiveThread = owner.GetThread(neighbor.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Content = sidebar, Width = 420, Height = 850 };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && Row(first.ThreadId) is not null && Row(second.ThreadId) is not null &&
                Row(neighbor.ThreadId) is not null && ExactStates(firstState, secondState),
                "three local pinned rows with unequal durable ranks mount in the native sidebar");
            ApplyBatch();
            var undo = Undo()!;
            var command = undo.Command!;
            var token = undo.CommandParameter;
            Require(token is not null && vm.ActiveThread?.ThreadId == neighbor.ThreadId && peer.ReadComposerDraft(neighbor.ThreadId) == draft,
                "the one-shot bulk offer never changes the independent active draft");
            Click(window, undo);
            WaitFor(() => ExactStates(firstState, secondState) && Undo() is null,
                "one physical Undo restores both exact prior ranks and retires the batch offer");

            ApplyBatch();
            var liveUndo = Undo()!;
            Require(!Equals(token, liveUndo.CommandParameter), "a second real batch publishes a distinct Undo offer");
            var peerBefore = peer.ReadThreadUiStates()[second.ThreadId];
            var peerPin = peerBefore with { IsPinned = true, SortIndex = 27 };
            peer.WriteThreadUiStates([new(second.ThreadId, peerPin)]);
            Require(peer.ReadThreadUiStates()[second.ThreadId] == peerPin && Undo() is { IsEffectivelyEnabled: true },
                "an independent local owner repins with a new rank while the second batch Undo is live");
            Click(window, Undo()!);
            WaitFor(() => ExactStates(firstState, peerPin) && Undo() is null,
                "live batch Undo restores only the unchanged receipt and preserves the peer's later exact pin and rank");

            vm.SetPinned(vm.Threads.Single(row => row.ThreadId == first.ThreadId), false);
            WaitFor(() => !peer.ReadThreadUiStates()[first.ThreadId].IsPinned, "a later independent unpin is durable");
            var later = peer.ReadThreadUiStates()[first.ThreadId];
            command.Execute(token);
            Pump(90);
            Require(ExactStates(later, peerPin) && Undo() is null && vm.ActiveThread?.ThreadId == neighbor.ThreadId &&
                peer.ReadComposerDraft(neighbor.ThreadId) == draft && peer.ReadComposerQueue().Count == 0 &&
                peer.ListThreads().All(t => t.Turns.Count == 0),
                "a consumed batch token cannot undo a later independent pin change, switch threads or send the draft");

            void ApplyBatch()
            {
                Mark(first.ThreadId);
                Mark(second.ThreadId);
                // Native Ctrl/Meta gives the active same-shelf neighbor an implicit first mark.
                // Remove that mark by the same real modifier gesture, not by mutating selection state.
                if (vm.SelectedThreads.Any(t => t.ThreadId == neighbor.ThreadId)) Mark(neighbor.ThreadId);
                var marked = vm.SelectedThreads.Select(t => t.ThreadId).ToHashSet();
                Require(marked.SetEquals([first.ThreadId, second.ThreadId]),
                    $"physical modifier marks must target exactly the two pins (actual {string.Join(",", marked)}; " +
                    $"expected {first.ThreadId},{second.ThreadId}; neighbor {neighbor.ThreadId})");
                Require(vm.ActiveThread?.ThreadId == neighbor.ThreadId,
                    $"modifier marking cannot switch away from the active neighbor (active {vm.ActiveThread?.ThreadId})");
                Require(ExactStates(firstState, secondState), "physical batch marking must not write any pin state or rank");

                var point = Center(Row(second.ThreadId)!, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                    .SingleOrDefault(context => context.IsOpen)) is not null, "the selected pinned row opens its real native batch context menu");
                var action = menu!.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "SidebarBulkUnpin");
                Require(action is { IsEnabled: true },
                    "native sidebar bulk unpin red: the real selected-pins context menu offers one batch Unpin action");
                WaitFor(() => action!.IsEffectivelyVisible && action.Bounds is { Width: > 0, Height: > 0 },
                    "the actual batch Unpin menu action is visible and laid out");
                var popup = TopLevel.GetTopLevel(action!) ?? throw new InvalidOperationException("No native bulk unpin popup.");
                var click = action!.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("Bulk Unpin has no popup hit point.");
                popup.MouseMove(click); popup.MouseDown(click, MouseButton.Left); popup.MouseUp(click, MouseButton.Left);
                WaitFor(() => AppliedOnlyToSelected() &&
                    !vm.IsBatchSelection && Undo() is { IsEffectivelyEnabled: true },
                    "one real menu click unpins exactly the selected rows with one native Undo offer");
            }

            bool ExactStates(ThreadUiState expectedFirst, ThreadUiState expectedSecond)
            {
                var states = peer.ReadThreadUiStates();
                return states.TryGetValue(first.ThreadId, out var a) && a == expectedFirst &&
                    states.TryGetValue(second.ThreadId, out var b) && b == expectedSecond &&
                    states.TryGetValue(neighbor.ThreadId, out var c) && c == neighborState;
            }
            bool AppliedOnlyToSelected()
            {
                var states = peer.ReadThreadUiStates();
                return states.TryGetValue(first.ThreadId, out var a) &&
                    (a with { SortIndex = firstState.SortIndex }) == (firstState with { IsPinned = false }) &&
                    states.TryGetValue(second.ThreadId, out var b) &&
                    (b with { SortIndex = secondState.SortIndex }) == (secondState with { IsPinned = false }) &&
                    states.TryGetValue(neighbor.ThreadId, out var c) && c == neighborState;
            }
            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds is { Width: > 0, Height: > 0 } && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            Button? Undo() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Bounds.Height > 0 && button.Name == "UndoSidebarBulkUnpin");
            void Mark(string id)
            {
                var target = Row(id)!;
                var at = Center(target, window);
                var hit = window.InputHitTest(at) as Visual;
                var hitButton = hit is Button button ? button : hit?.GetVisualAncestors().OfType<Button>().FirstOrDefault();
                Require(ReferenceEquals(hitButton, target),
                    $"the modifier click physically hits the pinned row {id}, not its child action (hit {hit?.GetType().Name}, button {hitButton?.Name})");
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.MouseDown(at, MouseButton.Left, modifier);
                window.MouseUp(at, MouseButton.Left, modifier);
                Pump(100);
                Console.WriteLine($"Native bulk unpin marks after actual hit {id} ({hit?.GetType().Name}): " +
                    $"[{string.Join(",", vm.SelectedThreads.Select(t => t.ThreadId))}], active {vm.ActiveThread?.ThreadId}");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
