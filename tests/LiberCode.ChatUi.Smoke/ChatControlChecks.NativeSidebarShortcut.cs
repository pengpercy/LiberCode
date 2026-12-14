using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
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
    }
}
