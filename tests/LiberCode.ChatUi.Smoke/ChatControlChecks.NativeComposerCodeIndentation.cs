using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerCodeIndentation()
    {
        var root = Directory.CreateTempSubdirectory("libercode-composer-code-indent-");
        try
        {
            var db = Path.Combine(root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var thread = store.CreateThread("fixture", "Fixture", "Code draft", Selection);
            var other = store.CreateThread("fixture", "Fixture", "Another draft", Selection);
            const string before = "```js\nfunction f() {\n  body()\n```";
            const string after = "```js\nfunction f() {\n  body()\n  \n```";
            store.WriteComposerDraft(thread.ThreadId, before);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 820, Height = 450, Content = composer };
            try
            {
                window.Show();
                Pump(160);
                var textbox = composer.FindControl<TextBox>("MessageInput")!;
                Require(textbox.Text == before, "the original literal code draft is loaded through the actual Composer");
                var caret = before.IndexOf("body()", StringComparison.Ordinal) + 6;
                var expectedCaret = caret + 3;
                textbox.Focus();
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = caret;
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(110);
                Require(textbox.Text == after && textbox.CaretIndex == expectedCaret,
                    "plain native Enter in fenced code carries exactly the current indentation and caret");
                    Require(vm.ComposerText == after,
                    "the exact editor replacement reaches the view model: " + System.Text.Json.JsonSerializer.Serialize(vm.ComposerText));

                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, null);
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, null);
                Pump(110);
                Require(textbox.Text == before && vm.ComposerText == before,
                    "one native Undo restores the original code, including the closing marker");
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = caret;
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(110);
                Require(textbox.Text == after && vm.ComposerText == after, "the same real second Enter restores the indentation");

                // A real conversation change flushes the old owner's pending
                // edit before loading the next draft; rely on that route, not
                // on a timer that may not tick in the headless harness.
                vm.SelectThreadCommand.Execute(other);
                for (var i = 0; i < 120 && vm.ActiveThread?.ThreadId != other.ThreadId; i++) Pump(20);
                Require(vm.ActiveThread?.ThreadId == other.ThreadId, "the real thread selection and outgoing draft flush finished");
                using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                {
                    var persisted = reopened.ReadFullComposerDraftState(thread.ThreadId)?.Body;
                    Require(persisted == after, "the old owner's database retains the exact fenced text: " +
                        System.Text.Json.JsonSerializer.Serialize(persisted) + "; feedback: " + vm.AttachmentFeedback);
                    Require(reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                        "only literal editing happened; no message was sent or queued");
                }

                vm.ComposerText = "  regular prose";
                Pump(100);
                textbox.Focus();
                var end = textbox.Text!.Length;
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = end;
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(90);
                Require(textbox.Text == "  regular prose" + textbox.NewLine,
                    "a bare indented paragraph keeps the native unindented line break");

                var incompleteOpeners = new List<string>();
                foreach (var (opener, fence) in new[] { ("```ts", "```"), ("~~~py", "~~~") })
                {
                    vm.ComposerText = opener;
                    Pump(100);
                    Require(textbox.Text == opener && textbox.Focus(), "the actual text editor owns the exact unclosed literal language opener");
                    textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = opener.Length;
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(100);
                    var materialized = opener + textbox.NewLine + textbox.NewLine + fence;
                    var anchor = opener.Length + textbox.NewLine.Length;
                    Require(store.GetThread(other.ThreadId)?.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                        "physical plain Enter performed one unsent text edit only");
                    if (textbox.Text != materialized || vm.ComposerText != materialized || textbox.CaretIndex != anchor ||
                        textbox.SelectionStart != anchor || textbox.SelectionEnd != anchor)
                    {
                        incompleteOpeners.Add(opener);
                        continue;
                    }
                    window.KeyPress(Key.Z, undo, PhysicalKey.Z, null);
                    window.KeyRelease(Key.Z, undo, PhysicalKey.Z, null);
                    Pump(100);
                    Require(textbox.Text == opener && vm.ComposerText == opener,
                        "one actual Undo removes the generated blank line and closer without changing the language opener");
                }
                Require(incompleteOpeners.Count == 0,
                    "native composer fence opener old red: missing matching closing fence and empty caret line for " +
                    string.Join(", ", incompleteOpeners));
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
