using System.Reflection;
using Avalonia.Controls;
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
    internal static void NativeSidebarShortcut()
    {
        const string draft = "Keep this draft intact.";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("sidebar-keys", "Fixture", "Sidebar shortcuts", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var window = new MainWindow { Width = 1200, Height = 740, DataContext = vm };
        window.Show();
        try
        {
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var toggle = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ToggleSidebarCommand));
            vm.ComposerText = draft;
            Pump(260);
            double Width() => pane.ColumnDefinitions[0].Width.Value;
            var width = Width();
            Require(width >= 200 && sidebar.IsEffectivelyVisible && vm.IsSidebarOpen &&
                    editor.Focus() && editor.Text == draft, "the real composer and sidebar are mounted with an unsent draft");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            void Down(RawInputModifiers modifiers) => window.KeyPress(Key.B, modifiers, PhysicalKey.B, "b");
            void Up(RawInputModifiers modifiers) => window.KeyRelease(Key.B, modifiers, PhysicalKey.B, "b");
            void Press(RawInputModifiers modifiers)
            {
                Down(modifiers);
                Up(modifiers);
                Pump(260);
            }

            editor.SelectionStart = 5;
            editor.SelectionEnd = 9;
            Press(primary);
            Require(editor.IsFocused && editor.SelectedText == "this" && vm.IsSidebarOpen && sidebar.IsEffectivelyVisible,
                "a nonempty composer selection owns the formatting chord instead of collapsing navigation");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 9;
            Press(primary | RawInputModifiers.Shift);
            Require(vm.IsSidebarOpen && editor.IsFocused && editor.SelectionStart == editor.SelectionEnd,
                "an extra modified chord does not toggle the sidebar");
            // This chord now opens details; dismiss it before testing the sidebar outside a popup.
            Press(primary | RawInputModifiers.Shift);
            Down(primary);
            Pump(260);
            Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible && Width() == 0,
                "primary B with a collapsed composer selection hides the actual sidebar");
            Down(primary);
            Pump(260);
            Require(!vm.IsSidebarOpen && editor.IsFocused && editor.CaretIndex == 9,
                "holding the key cannot oscillate the sidebar or displace the draft caret");
            Up(primary);
            Press(primary);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && editor.IsFocused,
                "a fresh chord reopens the hidden sidebar from the editor");
            Near(Width(), width, "the restored sidebar keeps its prior width");
            Require(toggle.Focus() && toggle.IsFocused, "the ordinary toolbar can own keyboard focus without an editor");
            Press(primary);
            Require(!vm.IsSidebarOpen && !sidebar.IsEffectivelyVisible && Width() == 0,
                "primary B also works with no text input focused");
            Press(primary);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && vm.ComposerText == draft && editor.Text == draft &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "only sidebar visibility changes, leaving the unsent draft and conversation untouched");
        }
        finally { window.Close(); }

        if (!OperatingSystem.IsLinux()) return;
        CheckTerminalSidebarShortcut(mac: true);
        CheckTerminalSidebarShortcut(mac: false);
        Console.WriteLine("Terminal sidebar chord: injected Mac and Linux, F6 local, redirected bytes 2 and 1.");
    }

    private static void CheckTerminalSidebarShortcut(bool mac)
    {
        // Frozen keybindings.test.ts:492,508. Only the sidebar policy varies; the byte reader
        // is a local redirected process, not a user shell, and no global OS state changes.
        using var tab = new TerminalTab("sidebar-keys", "Local byte reader", "");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("terminal-keys", "Fixture", "Sidebar", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread, ActiveTerminal = tab, IsTerminalOpen = true, IsRightPanelOpen = false,
            IsSidebarOpen = true, IsThreadDetailsOpen = false, ComposerText = "unsent"
        };
        vm.Terminals.Add(tab);
        var window = (MainWindow)typeof(MainWindow).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(bool)], null)!.Invoke([mac]);
        window.Width = 1280;
        window.Height = 800;
        window.DataContext = vm;
        var fixture = Directory.CreateTempSubdirectory("lc-sidebar-keys-");
        try
        {
            using var session = AttachControlByteReader(tab, fixture);
            window.Show();
            window.Activate();
            Pump(320);
            var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var pane = window.FindControl<Grid>("PaneGrid")!;
            var width = pane.ColumnDefinitions[0].Width.Value;
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            var toolbar = window.FindControl<Grid>("LeadingToolbar")!.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.ToggleSidebarCommand));
            Require(window.IsActive && width >= 200 && sidebar.IsEffectivelyVisible && toolbar.Focus() && toolbar.IsFocused,
                "the workspace toolbar is mounted beside the open sidebar");
            void Down(RawInputModifiers mods) => window.KeyPress(Key.B, mods, PhysicalKey.B, "b");
            void Up(RawInputModifiers mods) => window.KeyRelease(Key.B, mods, PhysicalKey.B, "b");
            void Press(RawInputModifiers mods) { Down(mods); Up(mods); }
            const RawInputModifiers meta = RawInputModifiers.Meta;
            var primary = mac ? meta : RawInputModifiers.Control;
            Press(primary);
            Require(!vm.IsSidebarOpen, "the same injected policy already works outside the terminal");
            Press(primary);
            Pump(320);
            Require(vm.IsSidebarOpen && add.Focus() && add.IsFocused, "the drawer toolbar owns the next press");
            Press(meta);
            Require(vm.IsSidebarOpen && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) &&
                canvas.Focus() && canvas.IsFocused, "a drawer button is not the terminal input surface");
            Press(meta | RawInputModifiers.Shift);
            window.KeyPress(Key.ImeProcessed, meta, PhysicalKey.B, "b");
            window.KeyRelease(Key.ImeProcessed, meta, PhysicalKey.B, "b");
            Require(vm.IsSidebarOpen && !vm.IsThreadDetailsOpen && canvas.IsFocused, "modified and IME keys stay local");
            Down(meta);
            Require(vm.IsSidebarOpen != mac, "focused terminal: only the Mac Cmd+B chord hides the sidebar");
            Down(meta);
            Up(meta);
            Pump(320);
            Require(vm.IsSidebarOpen != mac && sidebar.IsEffectivelyVisible != mac && canvas.IsFocused &&
                pane.ColumnDefinitions[0].Width.Value == (mac ? 0 : width), "held Cmd+B cannot toggle twice or move focus");
            window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            window.KeyRelease(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Require(canvas.IsFocused && vm.IsSidebarOpen != mac, "F6 stays in the terminal after the sidebar chord");
            Press(meta);
            Pump(320);
            Require(vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && canvas.IsFocused, "a fresh press restores the sidebar");
            Near(pane.ColumnDefinitions[0].Width.Value, width, "terminal shortcut restores the same sidebar width");
            Press(RawInputModifiers.Control);
            Require(ReadControlByte(tab, 0, 2), "Ctrl+B reaches the terminal as the tmux prefix on both policies");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            Require(ReadControlByte(tab, 1, 1) && vm.IsSidebarOpen && canvas.IsFocused && vm.ComposerText == "unsent" &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "no duplicate byte, draft mutation or conversation change");
        }
        finally
        {
            window.Close();
            fixture.Delete();
        }
    }
}
