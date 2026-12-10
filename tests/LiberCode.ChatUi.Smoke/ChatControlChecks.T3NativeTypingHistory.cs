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
    internal static void T3NativeTypingHistory()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("typing-history-fixture", "Fixture", "Synthetic", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 640, Height = 430, Content = composer };
        var editor = composer.FindControl<TextBox>("MessageInput")!;
        window.Show();
        try
        {
            Pump(100);
            Require(editor.Focus() && string.IsNullOrEmpty(editor.Text), "native typing starts on an empty synthetic draft");
            Type("hello world");
            for (var i = 0; i < 5; i++)
            {
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            }
            Require(editor.Text == "hello ", "synthetic backspaces remove only the typed suffix");
            Type("there");
            Require(editor.Text == "hello there" && workspace.ComposerText == editor.Text && editor.CanUndo,
                "the native editor and draft agree after alternating insertion and deletion");
            var undone = new List<string>();
            while (editor.CanUndo && undone.Count < 32)
            {
                editor.Undo();
                Pump(25);
                undone.Add(editor.Text ?? "");
            }
            Console.WriteLine($"Native typing undo checkpoints: {string.Join(" | ", undone.Select(text => $"[{text}]"))}");
            Require(undone.Count > 0 && !editor.CanUndo && editor.Text != "hello there" &&
                workspace.ComposerText == (editor.Text ?? ""), "native undo rewinds the local draft and keeps the editor synchronized");
            // Unlike Tiptap, the native control may group the initial empty
            // state with typing or deletion. Do not treat that as equivalent.
            for (var count = 0; editor.CanRedo && count < 32; count++)
            {
                editor.Redo();
                Pump(25);
            }
            Require(!editor.CanRedo && editor.Text == "hello there" && workspace.ComposerText == editor.Text &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "redo restores only the local draft, without creating any outgoing turns");
        }
        finally { window.Close(); }

        void Type(string text)
        {
            foreach (var character in text) window.KeyTextInput(character.ToString());
            Pump(30);
        }
    }
}
