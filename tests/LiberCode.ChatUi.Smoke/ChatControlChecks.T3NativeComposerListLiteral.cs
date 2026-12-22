using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeComposerListLiteral()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("list-literal-fixture", "Fixture", "Literal list editing", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 640, Height = 470, Content = composer };
        window.Show();
        try
        {
            Pump(180);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var eol = editor.NewLine;

            Seed("- a");
            var explicitLines = eol + eol + "one" + eol + "two";
            clipboard.SetTextAsync(explicitLines).GetAwaiter().GetResult();
            editor.Paste();
            Pump(150);
            Require(editor.Text == "- a" + explicitLines && workspace.ComposerText == editor.Text,
                "literal paste after a list retains explicit paragraph and line separators");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == explicitLines,
                "inserting the literal list neighbor does not mutate the clipboard");

            PasteText("- a", "one" + eol + "two", "- a" + eol + eol + "one" + eol + "two",
                "native composer list prose paste red: ordinary multiline text starts after the list");
            PasteText("a", "one" + eol + "two", "aone" + eol + "two",
                "ordinary prose paste remains literal");
            PasteText("- a", "one", "- aone", "a single-line paste does not create a paragraph");
            PasteText("- [x] a", "one" + eol + "two", "- [x] aone" + eol + "two",
                "task checklist paste remains literal");

            foreach (var line in new[] { "* [x] done", "* [ ] " })
            {
                Seed(line);
                // Only the dedicated newline gesture; ordinary Enter may send.
                window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                Pump(100);
                Require(editor.Text == line + eol && workspace.ComposerText == editor.Text,
                    "literal task line gains exactly one newline and no synthetic marker");
            }

            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0 && workspace.Attachments.Count == 0,
                "literal list editing neither submits the draft nor attaches content");

            void PasteText(string original, string payload, string expected, string description)
            {
                Seed(original);
                clipboard.SetTextAsync(payload).GetAwaiter().GetResult();
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.V, primary, PhysicalKey.V, null);
                window.KeyRelease(Key.V, primary, PhysicalKey.V, null);
                Pump(180);
                Require(editor.Text == expected && workspace.ComposerText == expected &&
                    editor.CaretIndex == expected.Length && editor.SelectionStart == editor.SelectionEnd, description);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == payload,
                    "ordinary paste leaves clipboard text unchanged");
            }

            void Seed(string source)
            {
                workspace.ComposerText = source;
                Pump(80);
                editor.Focus();
                editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = source.Length;
            }
        }
        finally { window.Close(); }
    }
}
