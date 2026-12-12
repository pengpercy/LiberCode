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
    internal static void NativeComposerFenceExit()
    {
        var root = Directory.CreateTempSubdirectory("libercode-composer-fence-exit-");
        try
        {
            var db = Path.Combine(root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var thread = store.CreateThread("fixture", "Fixture", "Code draft", Selection);
            var other = store.CreateThread("fixture", "Fixture", "Another draft", Selection);
            const string before = "p\n```ts\nl1\n```";
            const string after = "p\nl1";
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
                var caret = before.IndexOf("l1", StringComparison.Ordinal);
                var expectedCaret = 2;
                textbox.Focus();
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = caret;
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                Pump(110);
                Require(textbox.Text == after && textbox.CaretIndex == expectedCaret,
                    "native Backspace at the first fenced line removes markers and preserves the body and preceding paragraph");
                Require(vm.ComposerText == after,
                    "the exact editor replacement reaches the view model: " + System.Text.Json.JsonSerializer.Serialize(vm.ComposerText));

                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, null);
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, null);
                Pump(110);
                Require(textbox.Text == before && vm.ComposerText == before,
                    "one native Undo restores the original code, including the closing marker");
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = caret;
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                Pump(110);
                Require(textbox.Text == after && vm.ComposerText == after, "the same native Backspace produces the unfenced body again");

                // A real conversation change flushes the old owner's pending
                // edit before loading the next draft; rely on that route, not
                // on a timer that may not tick in the headless harness.
                vm.SelectThreadCommand.Execute(other);
                for (var i = 0; i < 120 && vm.ActiveThread?.ThreadId != other.ThreadId; i++) Pump(20);
                Require(vm.ActiveThread?.ThreadId == other.ThreadId, "the real thread selection and outgoing draft flush finished");
                using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                {
                    var persisted = reopened.ReadFullComposerDraftState(thread.ThreadId)?.Body;
                    Require(persisted == after, "the old owner's database retains the exact unfenced text: " +
                        System.Text.Json.JsonSerializer.Serialize(persisted) + "; feedback: " + vm.AttachmentFeedback);
                    Require(reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                        "only literal editing happened; no message was sent or queued");
                }

                vm.ComposerText = "  regular prose";
                Pump(100);
                textbox.Focus();
                var end = textbox.Text!.Length;
                textbox.CaretIndex = textbox.SelectionStart = textbox.SelectionEnd = end;
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                Pump(90);
                Require(textbox.Text == "  regular pros", "ordinary Backspace still deletes one character");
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
