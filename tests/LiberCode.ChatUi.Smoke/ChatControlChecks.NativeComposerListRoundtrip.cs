using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerListRoundtrip(bool ordered)
    {
        // Frozen composer-list-continuation.test.ts:72–82, both inputs, physical keys.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var folder = Directory.CreateTempSubdirectory("libercode-list-roundtrip-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var database = Path.Combine(folder.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:list", folder.FullName);
            var owner = store.CreateThread("list", "Fixture", "List", Selection);
            var other = store.CreateThread("list", "Fixture", "Separate draft", Selection);
            var initial = ordered ? "1. parent\n2. child" : "- parent\n- child";
            var nested = ordered ? "1. parent\n   1. child" : "- parent\n  - child";
            store.WriteComposerDraft(owner.ThreadId, initial);
            store.WriteComposerDraft(other.ThreadId, "independent");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 810, Height = 460, Content = composer };
            window.Show();
            Pump(145);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            bool? handled = null;
            editor.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Tab) handled = e.Handled;
            }, RoutingStrategies.Bubble, handledEventsToo: true); // After Composer tunnel, before window traversal.
            Require(editor.Focus() && editor.Text == initial, "the native editor owns the original list draft");
            Place(initial);
            Tab();
            if (ordered)
            {
                Require(Edited(nested), "physical Tab still nests the ordered child and preserves its text caret");
                Tab(outdent: true);
                Require(Edited(initial), "Shift+Tab restores the numbered sibling and its exact original text caret");
            }
            else
            {
                Require(Edited(nested), "Tab nests the bullet child without moving its caret within the text");
                Tab(outdent: true);
                Require(Edited(initial), "Shift+Tab restores the bullet sibling and its exact original text caret");
            }

            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
            Pump(90);
            Require(editor.Text == nested && vm.ComposerText == nested, "one Undo restores just the outdented child");
            Place(nested);
            Tab(outdent: true);
            Require(Edited(initial), "outdent also works on an already nested list, without remembering the last Tab");
            Tab(outdent: true);
            Require(handled == false && editor.Text == initial && vm.ComposerText == initial,
                "a root sibling leaves unmatched Shift+Tab to native focus traversal");
            var fenced = "~~~md\n" + nested + "\n~~~";
            Replace(fenced);
            Tab(outdent: true);
            Require(Edited("~~~md\n" + (ordered ? "1. parent\n 1. child" : "- parent\n- child") + "\n~~~"),
                "a literal fenced line uses ordinary two-space code indentation, not a list edit");

            var originalCrLf = initial.Replace("\n", "\r\n", StringComparison.Ordinal);
            var nestedCrLf = nested.Replace("\n", "\r\n", StringComparison.Ordinal);
            Replace(originalCrLf);
            Tab();
            Require(Edited(nestedCrLf), "the native edit preserves the full CRLF separator");
            Tab(outdent: true);
            Require(Edited(originalCrLf), "outdent restores both CRLF bytes and the caret");
            vm.SelectThreadCommand.Execute(other);
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && vm.ComposerText == "independent",
                "switching owners restores the independent draft");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(reopened.ReadComposerDraft(owner.ThreadId) == originalCrLf &&
                reopened.ReadComposerDraft(other.ThreadId) == "independent" && reopened.ReadComposerQueue().Count == 0 &&
                reopened.ListThreads().Count == 2 && reopened.ListThreads().All(t => t.Turns.Count == 0),
                "SQLite stores only the authored list in its own draft, without sending or queueing");

            void Replace(string value)
            {
                Require(editor.Focus(), "the editor regains actual keyboard focus");
                editor.SelectAll();
                window!.KeyTextInput(value);
                Pump(80);
                Require(editor.Text == value && vm.ComposerText == value, "native replacement retains the authored list");
                Place(value);
            }
            void Place(string value) => editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = Caret(value);
            bool Edited(string expected) => handled == true && editor.IsFocused && editor.Text == expected &&
                vm.ComposerText == expected && editor.CaretIndex == Caret(expected) &&
                editor.SelectionStart == editor.SelectionEnd && editor.SelectionEnd == editor.CaretIndex;
            void Tab(bool outdent = false)
            {
                handled = null;
                var modifiers = outdent ? RawInputModifiers.Shift : RawInputModifiers.None;
                window!.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
                Pump(90);
                // Distinguish a native edit from a handled flag or selection observation failure.
                static string Escaped(string? value) => value?.Replace("\r", "\\r").Replace("\n", "\\n") ?? "<null>";
                Console.WriteLine($"List key shift={outdent} handled={handled} focused={editor.IsFocused} " +
                    $"caret={editor.CaretIndex} selection={editor.SelectionStart}:{editor.SelectionEnd} " +
                    $"text=[{Escaped(editor.Text)}] vm=[{Escaped(vm.ComposerText)}]");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            folder.Delete(recursive: true);
        }

        static int Caret(string text) => text.LastIndexOf("child", StringComparison.Ordinal) + 2;
    }
}
