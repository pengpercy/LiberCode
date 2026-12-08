using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerInlineTokens()
    {
        var root = Directory.CreateTempSubdirectory("libercode-offline-composer-tokens-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "workspace.db"));
            var thread = store.CreateThread("fixture", "Fixture", "Offline token draft", Selection);
            store.WriteSetting("project.location:fixture", root.FullName);
            var file = ComposerFileLink.Serialize("docs/My File (draft).md");
            var punctuated = ComposerFileLink.Serialize("C#/Program.cs");
            const string external = "[docs](https://example.invalid/docs)";
            var raw = $"Review {file} and {punctuated}. {external}";
            var preview = $"Review My File (draft).md and Program.cs. {external}";
            var saved = new StoredComposerPrompt(Guid.NewGuid(), thread.ThreadId, raw, Selection, null, null, 1);
            Require(store.TryQueueComposerPrompt(saved, false), "fixture uses the real local queue");
            var vm = new MainWindowViewModel(store)
                { ActiveThread = thread, IsQueueExpanded = true };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 890, Height = 650, Content = composer };
            window.Show();
            try
            {
                Pump(260);
                Require(vm.QueuedPrompts is [var queued] && queued.QueuePreviewText == preview,
                    "native workspace restored the persisted queue note and projects its basename");
                Require(composer.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Text == preview),
                    "real rendered queued preview uses only the local basename and preserves external links literally");
                Require(vm.QueuedPrompts.Single().Text == raw && store.ReadComposerQueue().Single().Text == raw,
                    "projection preserves the authored and SQLite payload byte-for-byte");

                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Require(editor.Focus(), "focus the actual compiled composer input");
                editor.Text = "Budget $20k";
                editor.CaretIndex = editor.Text.Length;
                Pump(180);
                Require(vm.ComposerText == "Budget $20k" && !vm.IsComposerMenuOpen,
                    "compact monetary notation stays ordinary native editor text");
                Require(vm.Attachments.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "literal file references cause no file read, attachment or dispatch");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, []);
            }
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Composer inline token projection: local queued edit preserves authored payload and money stays text.");
    }
}
