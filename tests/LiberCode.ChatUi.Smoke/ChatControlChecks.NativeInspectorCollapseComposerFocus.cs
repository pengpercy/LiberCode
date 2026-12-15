using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorCollapseComposerFocus()
    {
        // Frozen PreviewPanelShell.browser.test.tsx:33, case 34880d04f0d5ac6e.
        const string draft = "Keep this exact composer draft";
        const int start = 5;
        const int end = 15;
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("focus-return", "Fixture", "Inspector Focus Return", Selection);
        var workspace = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = thread, IsSidebarOpen = true, IsThreadDetailsOpen = false,
            ActiveRightPanelTab = "Files", IsRightPanelOpen = false, ComposerText = draft
        };
        var window = new MainWindow { Width = 1420, Height = 790, DataContext = workspace };
        window.Show();
        window.Activate();
        try
        {
            Pump(350);
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var files = inspector.FindControl<TextBox>("FileTreeSearchField")!;
            Require(!workspace.IsRightPanelOpen && editor.Focus() && editor.IsFocused,
                "the actual composer owns keyboard focus before opening Inspector");
            editor.CaretIndex = end;
            editor.SelectionStart = start;
            editor.SelectionEnd = end;
            Require(editor.Text == draft && editor.SelectedText == draft[start..end] && editor.CaretIndex == end,
                "the original editor holds a nonempty unsent selection");
            var menu = NativeMenu.GetMenu(window) ?? throw new InvalidOperationException("Missing actual window menu");
            var inspectorMenu = menu.Items.OfType<NativeMenuItem>()
                .SelectMany(item => item.Menu?.Items.OfType<NativeMenuItem>() ?? [])
                .Single(item => ReferenceEquals(item.Command, workspace.ToggleRightPanelCommand));
            var openInspector = inspectorMenu.Command ??
                throw new InvalidOperationException("Missing actual Inspector menu command");
            Require(openInspector.CanExecute(inspectorMenu.CommandParameter),
                "the actual Inspector menu action can open the pane");
            // Native menu invocation deliberately does not move focus off the originating composer.
            openInspector.Execute(inspectorMenu.CommandParameter);
            Pump(350);
            Require(workspace.IsRightPanelOpen && workspace.IsFilesTab && inspector.IsEffectivelyVisible &&
                    editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor),
                "the pane opens through its real menu command without moving the original composer focus");
            Require(files.IsEffectivelyVisible && files.Focus() && files.IsFocused &&
                    inspector.IsKeyboardFocusWithin && !editor.IsFocused,
                "the mounted Files search control now owns actual Inspector focus");

            var toolbar = window.FindControl<Control>("TrailingToolbar")!;
            var close = toolbar.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    ReferenceEquals(button.Command, workspace.ToggleRightPanelCommand));
            Click(window, close); // Pointer click on the real header; do not invoke the close command directly.
            Pump(350);
            Require(!workspace.IsRightPanelOpen && !inspector.IsEffectivelyVisible && !files.IsFocused,
                "the actual header click collapses Inspector");
            Require(editor.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), editor) &&
                    ReferenceEquals(window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput"), editor),
                "collapsing a pane opened from the composer restores focus to the exact original input");
            Require(editor.Text == draft && workspace.ComposerText == draft &&
                    editor.SelectionStart == start && editor.SelectionEnd == end && editor.CaretIndex == end &&
                    editor.SelectedText == draft[start..end] && workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "focus return preserves unsent text, selection, caret and conversation without sending");
            Console.WriteLine("Native Inspector collapse restores the exact composer focus and selection.");
        }
        finally { window.Close(); }
    }
}
