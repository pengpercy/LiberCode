using Avalonia.Controls;
using Avalonia.Headless;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeComposerBlockShortcutsLiteral()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("block-shortcut-fixture", "Fixture", "Literal block editing", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Content = composer, Width = 670, Height = 480 };
        window.Show();
        try
        {
            Pump(170);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var eol = editor.NewLine;

            VerifyInsertion("", 0, "a - b", "a - b");
            VerifyInsertion("", 0, "-x", "-x");
            var rawFence = "```" + eol + "code" + eol + "```";
            VerifyInsertion(rawFence, 3 + eol.Length, "- ", "```" + eol + "- code" + eol + "```");
            VerifyInsertion("> quoted", 2, "- ", "> - quoted");

            Require(workspace.Attachments.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "literal editor acceptances neither attach nor send");

            void VerifyInsertion(string before, int caret, string input, string expected)
            {
                workspace.ComposerText = before;
                Pump(85);
                Require(editor.Focus() && (editor.Text ?? "") == before, "seed an exact literal draft");
                editor.CaretIndex = caret;
                editor.SelectionStart = editor.SelectionEnd = caret;
                window.KeyTextInput(input);
                Pump(90);
                Require(editor.Text == expected && workspace.ComposerText == expected && editor.CaretIndex == caret + input.Length,
                    "native editor preserves input and insertion position without creating typed blocks");
            }
        }
        finally { window.Close(); }
    }
}
