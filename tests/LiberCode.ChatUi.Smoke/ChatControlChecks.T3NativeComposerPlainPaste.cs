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
    internal static void T3NativeComposerPlainPaste()
    {
        var engine = new InMemoryOrchestrationEngine();
        var active = engine.CreateThread("paste-boundary-fixture", "Fixture", "Current draft", Selection);
        var other = engine.CreateThread(active.ProjectId, "Fixture", "Other draft", Selection);
        var model = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = active };
        var composer = new Composer { DataContext = model };
        var window = new Window { Width = 900, Height = 550, Content = composer };
        window.Show();
        try
        {
            Pump(140);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus(), "the native composer receives the synthetic paste keystroke");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");

            Paste("x\r\n\r\ny\rz");
            Require(editor.Text == "x\n\ny\nz" && model.ComposerText == "x\n\ny\nz",
                "native clipboard paste normalizes CRLF and CR to LF, preserving the intervening blank line");

            const string literalLinks = "[Login](t3-thread://v2/env-1/thread-1)\n" +
                @"[Fix \[login\]](https://app.t3.codes/threads/env-1/thread-1)";
            Paste(literalLinks);
            Require(editor.Text == literalLinks && model.ComposerText == literalLinks && model.Attachments.Count == 0 &&
                model.ActiveThread?.ThreadId == active.ThreadId,
                "clipboard text without a native sidecar remains literal, including escaped brackets, without opening or importing a conversation");

            model.ActiveThread = other;
            Pump(90);
            Require(model.ComposerText.Length == 0 && engine.GetThread(active.ThreadId)!.Turns.Count == 0 &&
                engine.GetThread(other.ThreadId)!.Turns.Count == 0,
                "pasting in one synthetic draft does not leak into the other or send either draft");

            void Paste(string text)
            {
                editor.SelectionStart = 0;
                editor.SelectionEnd = editor.Text?.Length ?? 0;
                clipboard.SetTextAsync(text).GetAwaiter().GetResult();
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                Pump(170);
            }
        }
        finally { window.Close(); }
    }
}
