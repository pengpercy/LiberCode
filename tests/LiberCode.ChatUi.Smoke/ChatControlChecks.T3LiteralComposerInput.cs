using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 ComposerPromptEditorTiptap.input.browser.test.tsx:179, :321, :351, :366.
    private static void T3NativeLiteralComposerInput()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("literal-editor", "Fixture", "Literal input", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 900, Height = 580, Content = composer };
        window.Show();
        try
        {
            Pump(140);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            Require(input.Focus(), "headless fixture focuses the actual editable composer");
            const string underscores = "Check why __init__ is called twice";
            SetDraft(underscores, underscores.Length);
            Require(input.Text == underscores, "restored draft keeps literal underscore pairs");
            const string word = "clean _build and node";
            SetDraft(word, word.Length);
            window.KeyTextInput("_");
            Pump(55);
            Require(vm.ComposerText == word + "_", "typed underscore is not removed or rewritten");

            // The window is hosted by Avalonia.Headless; its in-memory clipboard is not the user's system clipboard.
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing synthetic clipboard.");
            foreach (var literal in new[]
            {
                "Read https://example.com/_handle_/status/1 and open src/__test__.tsx",
                "signal = (7 * 2**3 * 5)**4"
            })
            {
                SetDraft("", 0);
                clipboard.SetTextAsync(literal).GetAwaiter().GetResult();
                input.Paste();
                Pump(95);
                Require(vm.ComposerText == literal, "plain paste is retained verbatim without launching or sending");
            }
            SetDraft("before after", "before ".Length);
            clipboard.SetTextAsync("foo\nbar").GetAwaiter().GetResult();
            input.Paste();
            Pump(95);
            Require(vm.ComposerText == "before foo\nbarafter", "multi-line paste keeps the prefix and suffix around the caret");
            window.KeyTextInput("!");
            Pump(55);
            Require(vm.ComposerText == "before foo\nbar!after" && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "paste leaves the caret at the end of inserted content without sending");

            void SetDraft(string text, int caret)
            {
                vm.ComposerText = text;
                Pump(55);
                input.CaretIndex = caret;
                input.SelectionStart = caret;
                input.SelectionEnd = caret;
            }
        }
        finally { window.Close(); }
    }
}
