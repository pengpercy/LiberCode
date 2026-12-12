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
    internal static void NativeComposerListExit()
    {
        // Frozen composer-list-continuation.test.ts:36,47. Only plain Enter
        // bound to inserting a newline; the default Send gesture is not invoked.
        var folder = Directory.CreateTempSubdirectory("libercode-composer-list-exit-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(folder.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:list-fixture", folder.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var owner = store.CreateThread("list-fixture", "Fixture", "List exit", Selection);
            var other = store.CreateThread("list-fixture", "Fixture", "Other draft", Selection);
            const string first = "1. foo\n2. ";
            store.WriteComposerDraft(owner.ThreadId, first);
            store.WriteComposerDraft(other.ThreadId, "independent");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 830, Height = 530, Content = composer };
            window.Show();
            Pump(150);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus() && editor.Text == first, "the native editor owns the saved numbered draft");
            Enter();
            var rootExited = Edited("1. foo\n");
            const string nested = "1. parent\n   1. child\n      1. ";
            Replace(nested);
            Enter();
            Require(rootExited && Edited("1. parent\n   1. child\n   2. "),
                "native Enter exits the empty root and lifts a nested item only one level");
            Enter();
            Require(Edited("1. parent\n   1. child\n2. "), "second Enter continues the root counter");
            Enter();
            Require(Edited("1. parent\n   1. child\n"), "third Enter leaves the list without adding a blank line");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
            Pump(90);
            Require(editor.Text == "1. parent\n   1. child\n2. " && vm.ComposerText == editor.Text,
                "one Undo restores only the last removed list marker");

            foreach (var marker in new[] { "- ", "1)\t", "- [ ] ", "* [ ] " })
            {
                Replace(marker);
                Enter();
                Require(Edited(""), "an empty bullet, tab-spaced number or checkbox exits in place");
            }
            Replace("~~~md\n- ");
            Enter();
            Require(Edited("~~~md\n- \n"), "literal fenced code is never removed");
            Replace("- [ ] ");
            Enter(RawInputModifiers.Shift);
            Require(Edited("- [ ] \n"), "Shift+Enter still inserts a literal line break");
            Replace("1. [x] a\n2. [ ] ");
            Enter();
            const string final = "1. [x] a\n";
            Require(Edited(final), "an empty ordered task exits without changing its completed predecessor");
            vm.SelectThreadCommand.Execute(other);
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && vm.ComposerText == "independent",
                "switching away restores the unrelated draft");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Require(reopened.ReadComposerDraft(owner.ThreadId) == final && reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                reopened.ReadComposerQueue().Count == 0, "the exact final draft persisted without submitting or queuing");

            bool Edited(string expected) => editor.Text == expected && vm.ComposerText == expected &&
                editor.CaretIndex == expected.Length && editor.SelectionStart == editor.SelectionEnd && editor.IsFocused;
            void Replace(string text)
            {
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(75);
                Require(editor.Text == text, "native multiline replacement matches the authored list");
            }
            void Enter(RawInputModifiers modifiers = RawInputModifiers.None)
            {
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;
                window!.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
                Pump(90);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            folder.Delete(recursive: true);
        }
    }
}
