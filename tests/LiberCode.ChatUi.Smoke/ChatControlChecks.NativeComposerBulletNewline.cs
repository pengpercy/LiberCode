using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;
internal static partial class ChatControlChecks
{
    internal static void NativeComposerBulletNewline()
    {
        // Frozen T3 composer-list-continuation.test.ts:15,20, actual editor Enter.
        var folder = Directory.CreateTempSubdirectory("libercode-composer-bullet-enter-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var database = Path.Combine(folder.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:bullet-fixture", folder.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var owner = store.CreateThread("bullet-fixture", "Fixture", "Draft bullets", Selection);
            var other = store.CreateThread("bullet-fixture", "Fixture", "Another draft", Selection);
            store.WriteComposerDraft(owner.ThreadId, "- foo");
            store.WriteComposerDraft(other.ThreadId, "independent");
            workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            window = new Window { Width = 800, Height = 450, Content = composer };
            window.Show();
            Pump(145);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Text == "- foo" && editor.Focus(), "the real native Composer restores the bounded bullet draft and owns keyboard input");
            End();
            Enter();
            Require(editor.Text == "- foo\n- " && workspace.ComposerText == editor.Text && editor.CaretIndex == 8 &&
                editor.SelectionStart == editor.SelectionEnd,
                "native Enter continues the authored bullet without turning the draft into a send");
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Z, modifier, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, "z");
            Pump(90);
            Require(editor.Text == "- foo" && workspace.ComposerText == "- foo",
                "one actual native Undo removes the inserted continuation and nothing else");

            Replace("  * foo");
            Enter();
            Require(editor.Text == "  * foo\n  * " && workspace.ComposerText == editor.Text && editor.CaretIndex == editor.Text.Length,
                "native Enter keeps the exact spaces and marker of a nested item");
            Replace("plain prose");
            Enter();
            Require(editor.Text == "plain prose\n", "ordinary prose still receives a plain native newline");
            Replace("```text\n- literal");
            Enter();
            Require(editor.Text == "```text\n- literal\n", "a literal code line does not receive a Markdown bullet");
            Replace("- [x] done");
            Enter();
            const string final = "- [x] done\n- [ ] ";
            Require(editor.Text == final && workspace.ComposerText == final && editor.IsFocused &&
                editor.CaretIndex == final.Length && editor.SelectionStart == editor.SelectionEnd,
                "Enter after a checked item starts a fresh unchecked task");
            RunTimerLoop(); // Drive the native debounced draft save, not just layout.
            WaitFor(() => store.ReadComposerDraft(owner.ThreadId) == final,
                "the unchecked continuation persists as the exact unsent text");

            Replace("- [x] done");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 6;
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "待确认";
            try
            {
                // Inspect the composer handler before the platform handles the IME key.
                var key = new KeyEventArgs { Key = Key.Enter };
                typeof(Composer).GetMethod("HandleInputKey", hidden)!.Invoke(composer, [editor, key]);
                Require(!key.Handled && editor.Text == "- [x] done" && workspace.ComposerText == editor.Text,
                    "the task split defers Enter to the active preedit");
            }
            finally { presenter.PreeditText = ""; }
            Enter();
            Require(editor.Text == "- [x] \n- [ ] done" && workspace.ComposerText == editor.Text &&
                editor.IsFocused && editor.CaretIndex == 13 && editor.SelectionStart == editor.SelectionEnd,
                "Enter at the start of task text moves the suffix behind an unchecked task marker");
            window.KeyPress(Key.Z, modifier, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, modifier, PhysicalKey.Z, "z");
            Pump(90);
            Require(editor.Text == "- [x] done" && workspace.ComposerText == editor.Text,
                "one native Undo restores the checked item and its intact body");

            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 4;
            Enter();
            Require(editor.Text == "- [x\n] done" && workspace.ComposerText == editor.Text,
                "Enter inside a task checkbox never inserts a stray bullet");
            Replace("  * foo");
            Enter();
            workspace.SelectThreadCommand.Execute(other);
            for (var tick = 0; tick < 100 && workspace.ActiveThread?.ThreadId != other.ThreadId; tick++) Pump(20);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(workspace.ActiveThread?.ThreadId == other.ThreadId && workspace.ComposerText == "independent" &&
                reopened.ReadComposerDraft(owner.ThreadId) == "  * foo\n  * " &&
                reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                "the outgoing editor stores only its exact bullet draft and never sends or alters the other draft");

            void End() => editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;
            void Replace(string text)
            {
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(75);
                Require(editor.Text == text, "the actual native editor takes the replacement author text");
                End();
            }
            void Enter()
            {
                window!.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(85);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            folder.Delete(recursive: true);
        }
    }
}
