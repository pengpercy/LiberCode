using System.Reflection;
using System.Windows.Input;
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
    }
}
