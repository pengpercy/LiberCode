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
    internal static void NativeComposerOrderedNewline()
    {
        // Frozen composer-list-continuation.test.ts:26,86,96. Only plain Enter
        // bound to inserting a newline; the default Send gesture is not invoked.
        var folder = Directory.CreateTempSubdirectory("libercode-composer-ordered-enter-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(folder.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:list-fixture", folder.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var owner = store.CreateThread("list-fixture", "Fixture", "Ordered list", Selection);
            var other = store.CreateThread("list-fixture", "Fixture", "Other draft", Selection);
            const string first = "1. foobar";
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
            Enter(5);
            Require(Edited("1. fo\n2. obar", 9), "native newline splits the numbered item with its suffix after the next marker");
            foreach (var delimiter in new[] { ".", ")" })
            {
                Replace($"1{delimiter} a");
                Enter(4);
                Require(Edited($"1{delimiter} a\n2{delimiter} ", 8), "both ordered markers continue using the authored delimiter");
            }
            foreach (var boundary in new[] { "", "1) other list" })
            {
                var before = $"1. a\n2. b\n{boundary}\n3. untouched";
                Replace(before);
                Enter(4);
                Require(Edited($"1. a\n2. \n3. b\n{boundary}\n3. untouched", 8),
                    "only siblings before a blank line or a different delimiter are renumbered");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                Pump(90);
                Require(editor.Text == before && vm.ComposerText == before,
                    "one Undo restores the entire renumbered sibling block");
            }
            // The current default continues ordinary lists on Shift+Enter.
            // Explicitly turn the real bound setting off before retaining
            // the legacy literal-newline check, then restore it for the
            // remaining ordinary Enter controls.
            const string continuationKey = "client.composer.continueMarkdownLists";
            var continuation = vm.Settings.VisibleGroups.SelectMany(group => group.Pages)
                .Single(page => page.Name == "Chat").Cards.SelectMany(card => card.Rows)
                .Single(row => row.Name == "自动续写 Markdown 列表");
            Require(continuation.IsToggle && continuation.IsEnabled && store.ReadSetting(continuationKey) is null,
                "fresh native settings preserve the default enabled list-continuation preference");
            Replace("1. plain");
            Enter(8, RawInputModifiers.Shift);
            Require(Edited("1. plain\n2. ", 12), "default Shift+Enter continues the ordinary numbered list");
            continuation.IsEnabled = false;
            Require(store.ReadSetting(continuationKey) == "false", "explicitly disabled bound preference persists");
            Replace("1. plain");
            Enter(8, RawInputModifiers.Shift);
            Require(Edited("1. plain\n", 9), "Shift+Enter remains a literal newline when continuation is explicitly disabled");
            continuation.IsEnabled = true;
            Require(store.ReadSetting(continuationKey) == "true", "restored enabled preference persists");
            Console.WriteLine("Native ordered composer preference control: default Shift+Enter continues, explicitly disabled remains literal, restored setting persisted.");
            Replace("```md\n1. sample");
            Enter(15);
            Require(Edited("```md\n1. sample\n", 16), "literal fenced code is not edited as a list");
            Replace("1234567890. foo");
            Enter(15);
            Require(Edited("1234567890. foo\n", 16), "a ten-digit number is not a list");
            Replace("  09) first\n      1) child\n  10) next");
            Enter(11);
            const string final = "  09) first\n  10) \n      1) child\n  11) next";
            Require(Edited(final, 18), "indent and nested numbering survive the parent counter change");
            vm.SelectThreadCommand.Execute(other);
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && vm.ComposerText == "independent",
                "switching away restores the unrelated draft");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Require(reopened.ReadComposerDraft(owner.ThreadId) == final && reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                reopened.ReadComposerQueue().Count == 0, "the exact final draft persisted without submitting or queuing");

            bool Edited(string expected, int caret) => editor.Text == expected && vm.ComposerText == expected &&
                editor.CaretIndex == caret && editor.SelectionStart == editor.SelectionEnd && editor.IsFocused;
            void Replace(string text)
            {
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(75);
                Require(editor.Text == text, "native multiline replacement matches the authored list");
            }
            void Enter(int caret, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = caret;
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
