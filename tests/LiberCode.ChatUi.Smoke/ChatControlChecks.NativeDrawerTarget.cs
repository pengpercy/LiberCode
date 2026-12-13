using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDrawerTarget()
    {
        // Frozen terminalFocus.test.ts:27,58. Only inert display tabs, no process or input.
        var store = new InMemoryOrchestrationEngine();
        var a = store.CreateThread("drawer-target", "Fixture", "First", Selection);
        var b = store.CreateThread(a.ProjectId, "Fixture", "Second", Selection);
        using var first = new TerminalTab("display-a", "Display only", "");
        using var impostor = new TerminalTab(first.Id, "Same ID, other object", "");
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = a, ActiveTerminal = first, IsTerminalOpen = false, IsRightPanelOpen = false,
            ComposerText = "unchanged draft"
        };
        vm.Terminals.Add(first);
        var window = new MainWindow { Width = 1240, Height = 800, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            Pump(240);
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var toggle = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleTerminalCommand));
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            var primary = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var host = (Grid)primary.Parent!;
            host.Children.Remove(primary);
            Require(window.IsActive && editor.Focus() && !vm.IsTerminalOpen && !primary.IsAttachedToVisualTree(),
                "a real active window starts outside an unmounted drawer target");
            Click(window, toggle, 320);
            Require(vm.IsTerminalOpen && ReferenceEquals(vm.ActiveTerminal, first) && vm.Terminals.Count == 1 &&
                drawer.IsEffectivelyVisible && drawer.Bounds.Height > 0 && add.IsEffectivelyVisible,
                "the actual toolbar opens the drawer with the original display-only tab");
            var focusCount = 0;
            var wrong = Mount(impostor);
            Require(!wrong.IsFocused && !drawer.IsKeyboardFocusWithin, "a different session with the same ID never takes focus");
            host.Children.Remove(wrong);
            var target = Mount(first);
            Require(target.IsFocused && focusCount == 1, "late drawer target did not receive exactly one focus after toolbar open");
            host.Children.Remove(target);
            var remounted = Mount(first);
            Require(!remounted.IsFocused && focusCount == 1, "a consumed request is not replayed on remount");
            host.Children.Remove(remounted);

            Click(window, add, 140);
            var older = vm.ActiveTerminal!;
            Require(!ReferenceEquals(first, older) && older.WorkingDirectory is null, "the drawer plus opens another inert tab");
            Click(window, add, 140);
            var latest = vm.ActiveTerminal!;
            Require(!ReferenceEquals(older, latest) && latest.WorkingDirectory is null, "the next real plus replaces the target");
            var stale = Mount(older);
            Require(!stale.IsFocused && focusCount == 1, "the previous target cannot consume the newer request");
            host.Children.Remove(stale);
            var winner = Mount(latest);
            Require(winner.IsFocused && focusCount == 2, "only the last requested terminal gains focus");
            host.Children.Remove(winner);

            Click(window, add, 140);
            Require(editor.Focus(), "the user explicitly chooses the editor before mounting");
            var canceled = Mount(vm.ActiveTerminal!);
            Require(editor.IsFocused && !canceled.IsFocused && focusCount == 2 && vm.ComposerText == "unchanged draft",
                "late attachment does not steal keyboard input or touch the draft");
            host.Children.Remove(canceled);

            Click(window, toggle, 280);
            vm.ActiveTerminal = first;
            Click(window, toggle, 280);
            Require(vm.IsTerminalOpen && ReferenceEquals(vm.ActiveTerminal, first), "another explicit open is pending");
            vm.ActiveThread = b;
            Pump(120);
            Require(vm.ActiveThread?.ThreadId == b.ThreadId && vm.IsTerminalOpen && ReferenceEquals(vm.ActiveTerminal, first),
                "the second conversation still has the same inert display-only pane");
            var departed = Mount(first);
            Require(!departed.IsFocused && focusCount == 2 && vm.Terminals.All(tab => tab.WorkingDirectory is null) &&
                store.ListThreads().All(thread => thread.Turns.Count == 0), "the request belongs only to the departed visit");

            TerminalCanvas Mount(TerminalTab tab)
            {
                var canvas = new TerminalCanvas { Session = tab };
                canvas.GotFocus += (_, _) => focusCount++;
                host.Children.Add(canvas);
                Pump(140);
                Require(canvas.IsAttachedToVisualTree() && canvas.IsEffectivelyVisible && canvas.Bounds.Height > 0 &&
                    canvas.IsEffectivelyEnabled && ReferenceEquals(canvas.Session, tab), "the requested canvas was actually mounted");
                return canvas;
            }
        }
        finally
        {
            window.Close();
            foreach (var tab in vm.Terminals.Where(tab => !ReferenceEquals(tab, first))) tab.Dispose();
        }
    }
}
