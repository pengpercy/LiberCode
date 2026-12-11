using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDrawerThreadFocusReturn()
    {
        var store = new InMemoryOrchestrationEngine();
        var a = store.CreateThread("drawer-focus-return", "Fixture", "Terminal visit", Selection);
        var b = store.CreateThread(a.ProjectId, "Fixture", "Composer visit", Selection);
        using var tab = new TerminalTab("inert-drawer-return", "Display only", "");
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = a, ActiveTerminal = tab, IsTerminalOpen = true
        };
        var window = new MainWindow { Width = 1200, Height = 760, DataContext = vm };
        window.Show();
        try
        {
            Pump(220);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var search = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(row =>
                row.IsEffectivelyVisible && row.Classes.Contains("threadRow") &&
                row.DataContext is ThreadRow item && item.Thread.ThreadId == id);
            void Go(string id)
            {
                Click(window, Row(id), settleMs: 280);
                Require(vm.ActiveThread?.ThreadId == id, "the native sidebar actually selects the fixture conversation");
            }

            Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) && canvas.Focus() && canvas.IsFocused,
                "A starts with the real visible display-only drawer focused");
            Go(b.ThreadId);
            Require(!canvas.IsFocused && composer.Focus() && composer.IsFocused,
                "B does not inherit A's focus, and its actual editor accepts focus");
            Go(a.ThreadId);
            Require(canvas.IsEffectivelyVisible && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                "returning through the actual sidebar restores A's visible drawer focus");

            Go(b.ThreadId);
            vm.SelectThreadCommand.Execute(a);
            Require(vm.ActiveThread?.ThreadId == a.ThreadId && search.Focus() && search.IsFocused,
                "a deliberate newer focus arrives after navigation but before restoration");
            Pump(120);
            Require(search.IsFocused && !canvas.IsFocused, "restoration cannot steal a newer user focus");

            Go(b.ThreadId);
            vm.SelectThreadCommand.Execute(a);
            vm.SelectThreadCommand.Execute(b);
            Require(vm.ActiveThread?.ThreadId == b.ThreadId, "a second route wins before the first callback");
            Pump(120);
            Require(!canvas.IsFocused, "the cancelled return cannot steal focus in another thread");

            vm.IsTerminalOpen = false;
            Pump(200);
            Go(a.ThreadId);
            Require(!vm.IsTerminalOpen && !canvas.IsFocused && vm.Terminals.Count == 0 &&
                    ReferenceEquals(vm.ActiveTerminal, tab) && tab.WorkingDirectory is null,
                "return never reopens a hidden drawer or creates a real terminal");
        }
        finally { window.Close(); }
    }
}
