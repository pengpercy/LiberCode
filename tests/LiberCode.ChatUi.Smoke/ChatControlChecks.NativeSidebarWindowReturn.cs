using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarWindowReturn()
    {
        // ChatView.logic.browser.test.ts:5–32. Neither a forced focus nor a synthetic activation.
        const string draft = "Keep my draft";
        var store = new InMemoryOrchestrationEngine();
        store.CreateThread("focus", "Fixture", "One", Selection);
        store.CreateThread("focus", "Fixture", "Two", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true)
            { IsSidebarOpen = true, IsRightPanelOpen = false, IsTerminalOpen = false };
        vm.ActiveThread = vm.RecentThreads.First().Thread;
        vm.ComposerText = draft;
        var owner = vm.ActiveThread!.ThreadId;
        var window = new MainWindow { Width = 1300, Height = 820, DataContext = vm };
        window.Show();
        try
        {
            Pump(300);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var rows = sidebar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                b.Classes.Contains("threadRow") && b.DataContext is ThreadRow).ToArray();
            Require(window.IsActive && rows.Length == 2 && rows[0].DataContext is ThreadRow { IsSelected: true } &&
                editor.Text == draft && editor.IsEffectivelyEnabled, "the first of two real rows owns an editable draft");
            var clicked = rows[0];
            var tabbed = rows[1];
            var clickCount = 0;
            clicked.Click += (_, _) => clickCount++;
            editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = draft.Length;
            ClickFirst();
            ReturnToWindow(clicked);
            Require(Focused(editor), "returning to the same mouse-clicked row must refocus the composer");
            Require(editor.CaretIndex == draft.Length && editor.Text == draft && editor.SelectionStart == editor.SelectionEnd,
                "the restored composer keeps the exact draft and collapsed caret");

            ClickFirst();
            Press(Key.Tab, PhysicalKey.Tab);
            Require(Focused(tabbed), "real Tab moves to the second row without opening it");
            ReturnToWindow(tabbed);
            Require(Focused(tabbed) && !editor.IsFocused, "a keyboard-focused row keeps focus on window return");

            Press(Key.Up, PhysicalKey.ArrowUp);
            Require(Focused(clicked), "directional focus comes back to the original row");
            ReturnToWindow(clicked);
            Require(Focused(clicked) && !editor.IsFocused, "directional navigation does not revive an old click");

            ClickFirst();
            editor.SelectionStart = 5;
            editor.SelectionEnd = 7;
            ReturnToWindow(clicked);
            Require(Focused(clicked) && editor.SelectedText == "my", "a parked selection blocks the focus transfer");
            Require(clickCount == 3 && vm.ActiveThread?.ThreadId == owner && vm.ComposerText == draft &&
                store.ListThreads().All(t => t.Turns.Count == 0) && vm.QueuedPrompts.Count == 0,
                "window returns and keyboard traversal neither navigate nor submit or queue the draft");

            bool Focused(Control control) => control.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), control);
            void ClickFirst()
            {
                var count = clickCount;
                Click(window, clicked);
                window.MouseMove(new Point(window.Bounds.Width - 30, window.Bounds.Height / 2));
                Pump(90);
                Require(Focused(clicked) && clickCount == count + 1 && vm.ActiveThread?.ThreadId == owner,
                    "one genuine click leaves the selected row itself focused before activation changes");
            }
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(120);
            }
            void ReturnToWindow(Button expected)
            {
                var left = 0;
                var entered = 0;
                var restored = false;
                var identity = expected.DataContext;
                window.Deactivated += Left;
                window.Activated += Entered;
                try
                {
                    Require(Focused(expected), "the real row still owns focus on departure");
                    window.Hide();
                    Pump(120);
                    Require(!window.IsVisible && !window.IsActive && left == 1 && entered == 0,
                        "the headless platform actually deactivated the same main window");
                    window.Show();
                    Pump(260);
                    Require(window.IsVisible && window.IsActive && entered == 1 && left == 1 && restored,
                        "native activation must first restore the exact focused button and row instance");
                }
                finally
                {
                    window.Deactivated -= Left;
                    window.Activated -= Entered;
                }
                void Left(object? sender, EventArgs e) => left++;
                void Entered(object? sender, EventArgs e)
                {
                    entered++;
                    // WindowBase sets the focus scope immediately after raising Activated.
                    Dispatcher.UIThread.Post(() => restored = Focused(expected) &&
                        ReferenceEquals(expected.DataContext, identity), DispatcherPriority.Send);
                }
            }
        }
        finally { window.Close(); }
    }
}
