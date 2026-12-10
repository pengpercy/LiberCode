using Avalonia.Controls;
using Avalonia.Headless;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeLiteralContextUndo()
    {
        const string marker = "![caption](data:image/png;base64,YmluYXJ5)";
        const string original = "Before " + marker + " after";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("literal-undo-fixture", "Fixture", "Literal undo", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread, ComposerText = original };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 650, Height = 460, Content = composer };
        window.Show();
        try
        {
            Pump(180);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Text == original && editor.Focus(), "editable native draft contains an inert literal marker");
            const int start = 7;
            editor.CaretIndex = start + marker.Length;
            editor.SelectionStart = start;
            editor.SelectionEnd = start + marker.Length;
            window.KeyTextInput("replaced");
            Pump(100);
            Verify("Before replaced after", "replacing the selected literal marker");
            editor.Undo();
            Pump(100);
            Verify(original, "undo restores the exact marker bytes as text only");
            editor.Redo();
            Pump(100);
            Verify("Before replaced after", "redo restores the edit without creating context data");

            void Verify(string expected, string context)
            {
                Require(editor.Text == expected && workspace.ComposerText == expected &&
                    workspace.Attachments.Count == 0 && workspace.ReplyDraft is null &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0, context);
            }
        }
        finally { window.Close(); }
    }
}
