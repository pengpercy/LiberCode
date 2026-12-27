using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkspaceFocusCycle()
    {
        // Frozen workspaceFocus.browser.test.ts:44. The native inspector header
        // precedes the sidebar in XAML, but belongs after the composer in the cycle.
        const string draft = "Keep this draft";
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("focus-cycle", "Fixture", "Empty conversation", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = thread, IsSidebarOpen = true, IsThreadDetailsOpen = false,
            IsRightPanelOpen = true, IsTerminalOpen = false, ComposerText = draft
        };
        var window = new MainWindow { Width = 1440, Height = 780, DataContext = vm };
        var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.Show();
        window.Activate();
        try
        {
            Pump(350);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var start = sidebar.FindControl<Button>("NewConversationButton")!;
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!.FindControl<ScrollViewer>("MessageScroll")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var panel = window.FindControl<Button>("AddPanelButton")!;
            var flyout = (Flyout)panel.Flyout!;
            var originalTab = vm.ActiveRightPanelTab;
            Require(window.IsActive && start.Focus() && start.IsFocused && !flyout.IsOpen &&
                timeline.IsEffectivelyVisible && panel.IsEffectivelyVisible && input.IsEffectivelyVisible &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "four live regions surround an empty conversation");
            // The frozen declaration deliberately mounts panel before the sidebar.
            // Verify the actual native visual-tree traversal differs from the
            // desired logical cycle, not merely the XAML source order.
            var visualOrder = window.GetVisualDescendants().ToArray();
            var panelPosition = Array.IndexOf(visualOrder, panel);
            var sidebarPosition = Array.IndexOf(visualOrder, start);
            Require(panelPosition >= 0 && sidebarPosition > panelPosition,
                "the mounted inspector header precedes the sidebar in native visual-tree traversal");
            input.SelectionStart = 5;
            input.SelectionEnd = 9;
            NavigationMethod? arrival = null;
            timeline.GotFocus += (_, e) =>
            {
                if (ReferenceEquals(e.NewFocusedElement, timeline)) arrival = e.NavigationMethod;
            };
            var offset = timeline.Offset;
            Step(timeline, "F6 enters the empty conversation region instead of a message action");
            Require(arrival == NavigationMethod.Directional &&
                AutomationProperties.GetName(timeline) is "会话" or "Conversation",
                "the empty conversation announces its localized name on keyboard navigation");
            Step(input, "F6 enters the editor");
            CheckDraftSelection("entering the editor");
            var clearOnBlur = input.ClearSelectionOnLostFocus;
            Step(panel, "F6 reaches the inspector header without opening its menu");
            CheckDraftSelection("leaving the editor");
            Require(input.ClearSelectionOnLostFocus == clearOnBlur, "F6 restores the editor's ordinary blur behavior");
            Step(start, "F6 wraps from the panel to the sidebar");
            Step(panel, "Shift+F6 wraps backwards to the panel", RawInputModifiers.Shift);
            Console.WriteLine("Native frozen F6 :44 vectors: mounted visual order differs; sidebar, empty conversation, composer, panel, sidebar, reverse panel.");
            Step(input, "plain Shift+F6 goes back to the editor", RawInputModifiers.Shift);
            Step(timeline, "plain Shift+F6 reaches the empty conversation in reverse", RawInputModifiers.Shift);
            Step(start, "plain Shift+F6 returns to the sidebar", RawInputModifiers.Shift);
            Step(panel, "plain Shift+F6 wraps backwards again", RawInputModifiers.Shift);
            Step(input, "primary Shift+F6 goes back to the editor", primary | RawInputModifiers.Shift);
            CheckDraftSelection("returning to the editor");
            Require(timeline.Offset == offset, $"workspace focus must not scroll the conversation: {offset} -> {timeline.Offset}");
            Require(vm.ActiveRightPanelTab == originalTab, $"workspace focus must not replace the inspector tab: {originalTab} -> {vm.ActiveRightPanelTab}");
            Require(!flyout.IsOpen, "focusing Add Panel must not open its menu");

            void CheckDraftSelection(string step) =>
                Require(input.SelectionStart == 5 && input.SelectionEnd == 9 && input.SelectedText == "this",
                    $"{step} must preserve the selection: {input.SelectionStart}..{input.SelectionEnd}, {input.SelectedText}");
            Step(input, "an extra Alt modifier is not workspace navigation", RawInputModifiers.Alt);
            var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "尚未提交";
            try { Step(input, "preedit keeps the editor in charge"); }
            finally { presenter.PreeditText = ""; }
            Step(panel, "the primary F6 alias also advances", primary);

            flyout.ShowAt(panel);
            Pump(200);
            var menu = (StackPanel)flyout.Content!;
            var focused = menu.Children.OfType<Button>().Single(button => button.IsFocused);
            Press(TopLevel.GetTopLevel(menu)!, RawInputModifiers.None);
            Require(flyout.IsOpen && focused.IsFocused, "F6 cannot escape an open Add popup");
            flyout.Hide();
            Pump(100);

            vm.IsRightPanelOpen = false;
            Pump(350);
            Require(input.Focus() && !panel.IsEffectivelyVisible, "drawer header has closed");
            Step(start, "a closed inspector is skipped");
            var pane = window.FindControl<Grid>("PaneGrid")!;
            vm.IsSidebarOpen = false;
            // Visibility and the sidebar column change together on the final rendered frame.
            bool SidebarClosed() => !sidebar.IsEffectivelyVisible && pane.ColumnDefinitions[0].Width.Value == 0;
            var closing = System.Diagnostics.Stopwatch.StartNew();
            while (!SidebarClosed() && closing.ElapsedMilliseconds < 2000) Pump(16);
            Require(!vm.IsSidebarOpen && SidebarClosed(),
                $"sidebar did not collapse: open={vm.IsSidebarOpen}, visible={sidebar.IsEffectivelyVisible}, width={pane.ColumnDefinitions[0].Width.Value}");
            Require((input.IsFocused || input.Focus()) && input.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), input), "a closed sidebar leaves a live composer focus target");
            Require(!start.Focus() && input.IsFocused, "a hidden sidebar button cannot receive keyboard focus");
            Step(timeline, "both hidden regions are skipped");
            Step(input, "the two remaining regions wrap backwards", RawInputModifiers.Shift);

            vm.ToggleTerminalCommand.Execute(null);
            Pump(350);
            var terminal = window.FindControl<TerminalDrawer>("Terminal")!
                .FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            Require(vm.ActiveTerminal is { WorkingDirectory: null, RemoteHost: null } &&
                terminal.IsEffectivelyVisible && ReferenceEquals(terminal.Session, vm.ActiveTerminal) &&
                (terminal.IsFocused || terminal.Focus()) && terminal.IsFocused &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), terminal), "the inert terminal has focus");
            Step(terminal, "terminal function keys remain local");
            Require(input.Text == draft && vm.ComposerText == draft && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0, "no draft, conversation or send side effects");
            Console.WriteLine("Native F6 workspace focus: directional wrap, hidden regions, IME, popup and inert terminal.");
        }
        finally { window.Close(); }

        void Step(Control target, string message, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Press(window, modifiers);
            Require(target.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), target), message);
        }

        static void Press(TopLevel root, RawInputModifiers modifiers)
        {
            root.KeyPress(Key.F6, modifiers, PhysicalKey.F6, null);
            root.KeyRelease(Key.F6, modifiers, PhysicalKey.F6, null);
            Pump(45);
        }
    }
}
