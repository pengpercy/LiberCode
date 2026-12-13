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
    internal static void NativeComposerOrderedTab()
    {
        // Frozen T3 composer-list-continuation.test.ts:62, both numbered widths.
        var folder = Directory.CreateTempSubdirectory("libercode-native-composer-ordered-tab-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var database = Path.Combine(folder.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:ordered-fixture", folder.FullName);
            var owner = store.CreateThread("ordered-fixture", "Fixture", "Draft ordered list", Selection);
            var other = store.CreateThread("ordered-fixture", "Fixture", "Other draft", Selection);
            const string first = "1. parent\n2. child";
            const string wide = "10. parent\n11. child";
            const string nestedFirst = "1. parent\n   1. child";
            const string nestedWide = "10. parent\n    1. child";
            store.WriteComposerDraft(owner.ThreadId, first);
            store.WriteComposerDraft(other.ThreadId, "unrelated draft");
            workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            window = new Window { Width = 810, Height = 470, Content = composer };
            window.Show();
            Pump(145);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Text == first && editor.Focus(), "the real native editor opens and focuses an authored ordered list");
            PlaceOnChild(first);
            Tab();
            Require(editor.Text == nestedFirst && workspace.ComposerText == nestedFirst && editor.IsFocused &&
                editor.CaretIndex == ChildCaret(nestedFirst) && editor.SelectionStart == editor.SelectionEnd,
                "physical Tab nests the numbered child at its parent's content column and preserves its exact text caret");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
            Pump(80);
            Require(editor.Text == first && workspace.ComposerText == first,
                "one real Undo restores the original sibling without extra edits");

            Replace(wide);
            PlaceOnChild(wide);
            Tab();
            Require(editor.Text == nestedWide && workspace.ComposerText == nestedWide && editor.IsFocused &&
                editor.CaretIndex == ChildCaret(nestedWide),
                "the native ordered Tab honors the four-column parent and restarts the child at one");

            const string ordinary = "ordinary prose";
            Replace(ordinary);
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = ordinary.Length;
            Tab();
            Require(editor.Text == ordinary && workspace.ComposerText == ordinary,
                "Tab outside an ordered child does not rewrite the draft");

            Replace(wide);
            PlaceOnChild(wide);
            Tab();
            workspace.SelectThreadCommand.Execute(other);
            for (var tick = 0; tick < 100 && workspace.ActiveThread?.ThreadId != other.ThreadId; tick++) Pump(20);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(workspace.ActiveThread?.ThreadId == other.ThreadId && workspace.ComposerText == "unrelated draft" &&
                reopened.ReadComposerDraft(owner.ThreadId) == nestedWide && reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                reopened.ReadComposerQueue().Count == 0,
                "the exact native nested list persists only to its own draft; no message is sent or queued");

            void PlaceOnChild(string text) => editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = ChildCaret(text);
            void Replace(string text)
            {
                Require(editor.Focus(), "the real native editor owns replacement typing");
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(70);
                Require(editor.Text == text, "the native editor preserves multiline authored text before Tab");
            }
            void Tab()
            {
                window!.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Pump(85);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            folder.Delete(recursive: true);
        }

        static int ChildCaret(string text) => text.LastIndexOf("child", StringComparison.Ordinal) + 2;
    }
}
