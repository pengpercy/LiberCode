using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClosedDrawerFocusFallback()
    {
        const string draft = "Unsent dock draft";
        var store = new InMemoryOrchestrationEngine();
        var a = store.CreateThread("closed-drawer-focus", "Fixture", "Remembered drawer", Selection);
        var b = store.CreateThread(a.ProjectId, "Fixture", "Close drawer here", Selection);
        using var terminal = new TerminalTab("closed-drawer-inert", "Display only", "");
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = a, ActiveTerminal = terminal, IsTerminalOpen = true, ComposerText = draft
        };
        vm.Terminals.Add(terminal);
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
            var close = drawer.FindControl<Button>("TerminalCloseButton")!;
            void Go(string id, int settleMs = 280)
            {
                var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow data && data.Thread.ThreadId == id);
                Click(window, row, settleMs);
                Require(vm.ActiveThread?.ThreadId == id, "the actual sidebar switches to the requested conversation");
            }

            Require(canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, terminal) && canvas.Focus() && canvas.IsFocused,
                "A starts with native focus on the remembered display-only drawer");
            Go(b.ThreadId);
            vm.ComposerText = draft; // equal to A, so navigation is not testing text-replacement selection rules
            Click(window, close, settleMs: 280);
            Require(!vm.IsTerminalOpen && vm.ActiveTerminal is null && vm.Terminals.Count == 0 && terminal.WorkingDirectory is null,
                "the actual close button removed the display-only terminal without any PTY");

            // Invoke the same native selection command without the headless pointer pump;
            // the newer focus now really precedes the deferred restoration callback.
            vm.SelectThreadCommand.Execute(a);
            Require(vm.ActiveThread?.ThreadId == a.ThreadId && search.Focus() && search.IsFocused,
                "a new deliberate search focus is established before pending restoration");
            Pump(120);
            Require(search.IsFocused && !composer.IsFocused,
                "closing the remembered drawer cannot steal a newer deliberate focus");

            Go(b.ThreadId);
            Require(composer.Text == draft, "both fixture conversations contain the same authored draft");
            composer.SelectionStart = 2;
            composer.SelectionEnd = 7;
            Go(a.ThreadId);
            Require(composer.Text == draft, "the authored draft is already in the current native editor");
            Require(composer.IsFocused && !canvas.IsFocused,
                "returning to the thread of a closed remembered drawer focuses the real composer");
            Require(composer.SelectionStart == 2 && composer.SelectionEnd == 7 && vm.ComposerText == draft,
                "composer fallback preserves both draft and selection endpoints");
            Require(!vm.IsTerminalOpen && vm.ActiveTerminal is null && vm.Terminals.Count == 0,
                "fallback does not reopen or create a terminal");
        }
        finally { window.Close(); }
    }
}
