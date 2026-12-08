using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void ComposerStructuredEditing()
    {
        var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
        var engine = new InMemoryOrchestrationEngine();
        var original = engine.CreateThread("fixture", "Fixture", "Structured draft", model);
        var other = engine.CreateThread("fixture", "Fixture", "Other draft", model);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = original };
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 930, Height = 560, Content = composer };
        window.Show();
        try
        {
            Pump(140);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var clipboard = window.Clipboard!;
            input.Focus();
            var eol = input.NewLine;
            const string draft = "left code right";
            workspace.ComposerText = draft;
            Pump(50);
            Select(input, 5, 9);
            Invoke("InsertMarkdownQuote");
            Require(workspace.ComposerText == "left " + eol + "> code" + eol + eol + " right" &&
                input.CaretIndex == ("left " + eol + "> code").Length, "quote is one Markdown block with a caret before unchanged suffix");
            input.Undo();
            Pump(45);
            Require(workspace.ComposerText == draft, "one native undo restores the unquoted draft");
            input.Redo();
            Pump(45);
            Require(workspace.ComposerText.Contains("> code"), "native redo restores the quote");
            input.Undo();
            Pump(40);

            const string script = "````\n/bin/example --literal";
            clipboard.SetTextAsync(script).GetAwaiter().GetResult();
            Select(input, 5, 9);
            Invoke("PasteMarkdownCodeBlock");
            var expected = "left " + eol + "`````" + eol + script + eol + "`````" + eol + " right";
            Require(workspace.ComposerText == expected && input.SelectedText == script,
                "explicit clipboard action retains literal payload, keeps neighbors, and encloses longer fences");
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == script &&
                workspace.Attachments.Count == 0 && engine.GetThread(original.ThreadId)!.Turns.Count == 0,
                "formatting does not alter the clipboard, attach a file, or send a message");
            input.Undo();
            Pump(45);
            Require(workspace.ComposerText == draft, "one native undo restores the draft replaced by clipboard text");
            input.Redo();
            Pump(45);
            Require(workspace.ComposerText == expected, "native redo restores the formatted clipboard text");

            workspace.ActiveThread = other;
            Pump(130);
            Require(string.IsNullOrEmpty(workspace.ComposerText) && !input.CanUndo && !input.CanRedo,
                "switching drafts discards the other draft's native undo history");
            input.Focus();
            clipboard.SetTextAsync(new string('x', ComposerSubmissionValidator.ProviderTurnLimit)).GetAwaiter().GetResult();
            Invoke("PasteMarkdownCodeBlock");
            Require(string.IsNullOrEmpty(workspace.ComposerText) && workspace.AttachmentFeedback.Length > 0,
                "oversized fenced payload reports the limit without partially replacing the draft");
            var delayed = new DeferredPlainTextClipboard();
            clipboard.SetDataAsync(delayed).GetAwaiter().GetResult();
            Invoke("PasteMarkdownCodeBlock");
            Require(delayed.WasRead, "structured paste awaits the clipboard text");
            workspace.ActiveThread = original;
            Pump(60);
            workspace.ActiveThread = other;
            Pump(60);
            delayed.Content.SetResult("late original clipboard payload");
            Pump(70);
            Require(string.IsNullOrEmpty(workspace.ComposerText),
                "a delayed paste cannot overwrite a draft after switching away and back");
            Console.WriteLine("Composer structured editing: literal fenced clipboard, quote boundaries, undo/redo, draft ownership, payload limits.");
        }
        finally { window.Close(); }
        T3NativeClipboardContext();

        static void Select(TextBox editor, int start, int end)
        {
            editor.CaretIndex = end;
            editor.SelectionStart = start;
            editor.SelectionEnd = end;
        }

        void Invoke(string name)
        {
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var menu = input.ContextMenu!;
            menu.Open(input);
            Pump(50);
            var action = menu.Items.OfType<MenuItem>().Single(x => x.Name == name);
            Require(action.IsEnabled, $"context-menu action {name} is available");
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Pump(100);
        }
    }


    private sealed class DeferredPlainTextClipboard : IAsyncDataTransfer
    {
        private sealed class TextItem(DeferredPlainTextClipboard parent) : IAsyncDataTransferItem
        {
            public IReadOnlyList<DataFormat> Formats => [DataFormat.Text];
            public async Task<object?> TryGetRawAsync(DataFormat format)
            {
                if (format != DataFormat.Text) return null;
                parent.WasRead = true;
                return await parent.Content.Task;
            }
        }

        public TaskCompletionSource<string> Content { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool WasRead { get; private set; }
        public IReadOnlyList<DataFormat> Formats => [DataFormat.Text];
        public IReadOnlyList<IAsyncDataTransferItem> Items => [new TextItem(this)];
        public void Dispose() { }
    }
}
