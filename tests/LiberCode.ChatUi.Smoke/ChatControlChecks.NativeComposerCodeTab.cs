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
    internal static void NativeComposerCodeTab()
    {
        // Frozen T3 composer-code-block.test.ts:100–134, using real native selections.
        var folder = Directory.CreateTempSubdirectory("libercode-native-composer-code-tab-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var database = Path.Combine(folder.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:code-fixture", folder.FullName);
            var owner = store.CreateThread("code-fixture", "Fixture", "Fenced code", Selection);
            var other = store.CreateThread("code-fixture", "Fixture", "Other draft", Selection);
            const string opening = "before\n```ts\n";
            const string closing = "\n```\nafter";
            const string first = opening + "one\ntwo\nthree" + closing;
            store.WriteComposerDraft(owner.ThreadId, first);
            store.WriteComposerDraft(other.ThreadId, "unrelated draft");
            workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            window = new Window { Width = 810, Height = 470, Content = composer };
            window.Show();
            Pump(145);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Text == first && editor.Focus(), "the editor owns the original fenced draft");
            Tab(1, 9);
            Require(Edited("  one\n  two\n  three", 3, 15),
                "physical Tab shifts all three touched code lines and keeps the selected text endpoints");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
            Pump(80);
            Require(editor.Text == first && workspace.ComposerText == first, "one Undo removes the entire code indent");

            Replace(opening + "  one\n  two" + closing);
            Tab(2, 9, outdent: true);
            Require(Edited("one\ntwo", 0, 5), "Shift+Tab removes one indent from each touched row");
            Tab(0, 7, outdent: true);
            Require(Edited("one\ntwo", 0, 7), "at minimum indent Shift+Tab stays in the same editor and selection");
            Tab(7, 0);
            Require(Edited("  one\n  two", 11, 2), "a backwards selection retains both its anchor and its head");
            Replace(opening + "  a\n  b" + closing);
            Tab(2, 5, outdent: true);
            Require(Edited("a\nb", 0, 2), "an endpoint inside removed whitespace maps to its new line start");

            const string crossing = "```\na\n```\n```\nb\n```";
            Replace(crossing);
            Tab(4, 14, offset: 0);
            Require(editor.Text == crossing && workspace.ComposerText == crossing,
                "a selection spanning two identical fences is never shifted as one block");
            foreach (var newline in new[] { "\n", "\r\n" })
            {
                var code = "a" + newline + newline + "b";
                var fence = "```" + newline;
                Replace(fence + code + newline + "```");
                Tab(0, code.Length, offset: fence.Length);
                Require(editor.Text == fence + "  a" + newline + newline + "  b" + newline + "```" &&
                    workspace.ComposerText == editor.Text && editor.IsFocused,
                    "imported blank rows and the exact authored line endings survive code indentation");
            }
            const string final = "```\r\n  a\r\n\r\n  b\r\n```";
            workspace.SelectThreadCommand.Execute(other);
            for (var tick = 0; tick < 100 && workspace.ActiveThread?.ThreadId != other.ThreadId; tick++) Pump(20);
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(workspace.ActiveThread?.ThreadId == other.ThreadId && workspace.ComposerText == "unrelated draft" &&
                reopened.ReadComposerDraft(owner.ThreadId) == final && reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                reopened.ReadComposerQueue().Count == 0,
                "the exact native indented block persists only to its own draft; no message is sent or queued");

            bool Edited(string body, int anchor, int head) => editor.Text == opening + body + closing &&
                workspace.ComposerText == editor.Text && editor.IsFocused &&
                editor.SelectionStart == opening.Length + anchor && editor.SelectionEnd == opening.Length + head;
            void Replace(string text)
            {
                Require(editor.Focus(), "the real native editor owns replacement typing");
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(70);
                Require(editor.Text == text, "the native editor preserves multiline authored text before Tab");
            }
            void Tab(int anchor, int head, bool outdent = false, int? offset = null)
            {
                var start = offset ?? opening.Length;
                editor.CaretIndex = start + head;
                editor.SelectionStart = start + anchor;
                editor.SelectionEnd = start + head;
                Require(editor.IsFocused && editor.SelectionStart == start + anchor && editor.SelectionEnd == start + head,
                    "the native input holds the authored selection before the physical key");
                var modifiers = outdent ? RawInputModifiers.Shift : RawInputModifiers.None;
                window!.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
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
