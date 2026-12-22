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
    internal static void NativeComposerTriggerDismissal()
    {
        // Frozen useComposerTriggerState.ts:24–45; only native command text,
        // not the browser's specialized rich-editor caret state.
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("fixture", "Fixture", "Dismiss suggestions", Selection);
        var second = engine.CreateThread("fixture", "Fixture", "Independent draft", Selection);
        var workspace = CreateT3UiWorkspace(engine, first);
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 900, Height = 620, Content = composer };
        window.Show();
        window.Activate();
        try
        {
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var rows = composer.FindControl<ItemsControl>("SuggestionRows")!;
            WaitFor(() => window.IsActive && editor.IsEffectivelyVisible && editor.Focus() && editor.IsFocused,
                "a visibly mounted native draft editor owns real input");
            Type("/m");
            WaitFor(() => editor.Text == "/m" && workspace.ComposerText == "/m" && editor.CaretIndex == 2 &&
                workspace.IsComposerMenuOpen && VisibleModelSuggestion(), "real typing mounts the local /model suggestion");
            Press(Key.Escape, PhysicalKey.Escape);
            WaitFor(() => !workspace.IsComposerMenuOpen && !VisibleModelSuggestion() && editor.IsFocused && editor.Text == "/m",
                "physical Escape closes the mounted menu without replacing the owned draft");
            Type("o");
            WaitFor(() => editor.Text == "/mo" && workspace.ComposerText == "/mo" && editor.CaretIndex == 3,
                "real typing extends the same dismissed token without choosing an action");
            Pump(120);
            Require(!workspace.IsComposerMenuOpen && !VisibleModelSuggestion(),
                "native composer Escape trigger red: extending the exact dismissed token must not reopen suggestions");

            Press(Key.Left, PhysicalKey.ArrowLeft);
            Press(Key.Right, PhysicalKey.ArrowRight);
            Require(editor.Text == "/mo" && editor.CaretIndex == 3 && !workspace.IsComposerMenuOpen,
                "moving within the exact dismissed token leaves it closed");

            workspace.SelectThreadCommand.Execute(second);
            WaitFor(() => workspace.ActiveThread?.ThreadId == second.ThreadId && string.IsNullOrEmpty(editor.Text) && editor.Focus(),
                "switching conversations returns real focus to the independent empty draft");
            Type("/mo");
            WaitFor(() => workspace.IsComposerMenuOpen && VisibleModelSuggestion(),
                "the same token in a different owner opens normally");

            Press(Key.Escape, PhysicalKey.Escape);
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Press(Key.A, PhysicalKey.A, primary);
            Press(Key.Back, PhysicalKey.Backspace);
            WaitFor(() => string.IsNullOrEmpty(editor.Text) && !workspace.IsComposerMenuOpen,
                "physically deleting the token returns to a neutral draft");
            Type("/mo");
            WaitFor(() => workspace.IsComposerMenuOpen && VisibleModelSuggestion(),
                "entering a new token after deletion opens suggestions again");
            Require(!workspace.IsModelPickerOpen && engine.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                engine.GetThread(second.ThreadId)!.Turns.Count == 0 && workspace.Attachments.Count == 0,
                "dismissing, switching, or reopening suggestions never accepts a command, sends, or attaches");

            bool VisibleModelSuggestion() => rows.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.DataContext is ComposerSuggestion { Label: "/model" });

            void Type(string text)
            {
                foreach (var character in text)
                {
                    window.KeyTextInput(character.ToString());
                    Pump(90);
                }
            }

            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(90);
            }
        }
        finally { window.Close(); }
    }
}
