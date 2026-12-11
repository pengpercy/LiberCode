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
    internal static void NativeComposerInlineEmphasis()
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-composer-inline-emphasis-");
        try
        {
            var path = Path.Combine(root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:emphasis-fixture", root.FullName);
            var current = store.CreateThread("emphasis-fixture", "Fixture", "First draft", Selection);
            var target = store.CreateThread("emphasis-fixture", "Fixture", "Other draft", Selection);
            store.WriteComposerDraft(current.ThreadId, "word");
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(current.ThreadId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 530, Content = composer };
            try
            {
                window.Show();
                Pump(180);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Require(input.Text == "word", "the real Composer loads the SQLite fixture draft");
                Select(0, 4);
                window.KeyTextInput("*");
                Pump(120);
                Require(input.Text == "*word*" && vm.ComposerText == "*word*",
                    "typing an asterisk in the native selected word preserves and emphasizes the exact selection");
                Require(input.SelectionStart == 1 && input.SelectionEnd == 5, "only the original text stays selected");
                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, null);
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, null);
                Pump(110);
                Require(input.Text == "word" && vm.ComposerText == "word", "one normal editor Undo reverts the structured edit");
                Select(0, 4);
                window.KeyTextInput("*");
                Pump(110);
                vm.SelectThreadCommand.Execute(target);
                for (var iteration = 0; iteration < 120 && vm.ActiveThread?.ThreadId != target.ThreadId; iteration++) Pump(20);
                Require(vm.ActiveThread?.ThreadId == target.ThreadId, "a real thread change flushes the exact outgoing draft");
                using (var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                    Require(fresh.ReadFullComposerDraftState(current.ThreadId)?.Body == "*word*" &&
                        fresh.GetThread(current.ThreadId)!.Turns.Count == 0 && fresh.ReadComposerQueue().Count == 0,
                        "the original owner reopens with the edited draft and nothing was sent");
                Set("word");
                Select(4, 4);
                window.KeyTextInput("*");
                Pump(90);
                Require(input.Text == "word*", "without a selection an asterisk remains a literal insertion");
                Set("word");
                Select(0, 4);
                window.KeyTextInput("x");
                Pump(90);
                Require(input.Text == "x", "ordinary replacement input continues to replace the selection");
                Set("```\nword\n```");
                Select(4, 8);
                window.KeyTextInput("*");
                Pump(90);
                Require(input.Text == "```\n*\n```", "a fenced code selection keeps the normal literal replacement");

                void Select(int start, int end)
                {
                    input.Focus();
                    input.CaretIndex = end;
                    input.SelectionStart = start;
                    input.SelectionEnd = end;
                    Pump(30);
                }
                void Set(string text)
                {
                    vm.ComposerText = text;
                    Pump(90);
                }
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
