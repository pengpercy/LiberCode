using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;
internal static partial class ChatControlChecks
{
    internal static void NativeComposerItalicTyping()
    {
        // Frozen T3 ComposerPromptEditorTiptap.input.browser.test.tsx:195.
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("italic-fixture", "Fixture", "Owner", Selection);
        var other = engine.CreateThread("italic-fixture", "Fixture", "Other", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = owner };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 730, Height = 440, Content = composer };
        var editor = composer.FindControl<TextBox>("MessageInput")!;
        window.Show();
        try
        {
            Pump(100);
            Require(editor.Focus(), "the native composer has actual keyboard focus");
            Type("ship it ");
            Italic();
            Require(editor.Text == "ship it " && editor.CaretIndex == 8,
                "arming collapsed italic without typing inserts no empty Markdown syntax");
            Type("n");
            Type("ow");
            Italic();
            Type(" done");
            Require(editor.IsFocused && editor.SelectionStart == editor.SelectionEnd &&
                editor.Text == "ship it *now* done" && workspace.ComposerText == editor.Text &&
                editor.CaretIndex == editor.Text.Length,
                "the real collapsed Mod+I action formats only the typed word and resumes plain text at its end");

            Type(" ");
            Italic();
            workspace.ActiveThread = other;
            Pump(100);
            Require(editor.Focus(), "the other draft keeps native editor focus");
            Type("unformatted other ");
            Italic();
            Type("two");
            Type(" ");
            Require(editor.Text == "unformatted other *two* ", "typing space keeps a balanced mark while the next word is pending");
            Type("words");
            Italic();
            Require(editor.Text == "unformatted other *two words*" && workspace.ComposerText == editor.Text,
                "real typing can extend one balanced italic run across words in the current draft");
            workspace.ActiveThread = owner;
            Pump(100);
            Require(editor.Focus(), "the original draft receives focus without remounting the composer");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;
            Type("safely");
            Require(editor.Text == "ship it *now* done safely" && workspace.ComposerText == editor.Text && editor.CanUndo &&
                engine.GetThread(owner.ThreadId)!.Turns.Count == 0 && engine.GetThread(other.ThreadId)!.Turns.Count == 0,
                "an armed formatting mode cannot revive after switching draft visits; text remains native and unsent");
        }
        finally { window.Close(); }

        void Italic()
        {
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.I, modifier, PhysicalKey.I, "i");
            window.KeyRelease(Key.I, modifier, PhysicalKey.I, "i");
            Pump(65);
        }

        void Type(string text)
        {
            window.KeyTextInput(text);
            Pump(45);
        }
    }
}
