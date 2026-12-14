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
    internal static void NativeComposerOrderedJoin()
    {
        // composer-block-shortcuts.test.ts:94–98. The caret before b is offset 6 in the literal draft.
        const string original = "1. a\n\nb";
        const string joined = "1. ab";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("lc-ordered-join-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(root.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:join", root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var owner = store.CreateThread("join", "Fixture", "Ordered list", Selection);
            var other = store.CreateThread("join", "Fixture", "Other draft", Selection);
            store.WriteComposerDraft(owner.ThreadId, original);
            store.WriteComposerDraft(other.ThreadId, "independent");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 830, Height = 530, Content = composer };
            window.Show();
            Pump(160);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(editor.Focus() && editor.Text == original && vm.ComposerText == original, "the active saved draft is editable");
            At(6);
            Back(RawInputModifiers.None);
            Require(Joined(), "plain Backspace must join b to the final ordered item in one edit");
            Undo();
            At(6);
            Back(mod);
            Require(Joined(), "Mod+Backspace must join exactly the same two lines without erasing the item");
            Undo();

            Replace("1. a\n\nb\n7. later");
            At(6);
            Back(RawInputModifiers.None);
            Require(editor.Text == "1. ab\n7. later" && vm.ComposerText == editor.Text && editor.CaretIndex == 4,
                "the following list is never renumbered");
            Replace("~~~md\n1. a\n\nb\n~~~");
            At(editor.Text!.IndexOf('b'));
            Back(RawInputModifiers.None);
            Require(editor.Text == "~~~md\n1. a\nb\n~~~", "inside a fence only the ordinary line break is removed");
            Replace("1. a\n\n\nb");
            At(7);
            Back(RawInputModifiers.None);
            Require(editor.Text == original, "an extra blank line keeps normal Backspace semantics");
            At(6);
            Back(RawInputModifiers.Shift);
            Require(editor.Text != joined, "a different chord does not use the ordered join");
            Replace(original);
            editor.SelectionStart = 6;
            editor.SelectionEnd = 7;
            Back(RawInputModifiers.None);
            Require(editor.Text == "1. a\n\n", "a selection still deletes only its selected character");

            Replace(original);
            At(6);
            Back(mod);
            Require(Joined(), "the joined draft is still local and focused");
            vm.SelectThreadCommand.Execute(other);
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && vm.ComposerText == "independent",
                "switching conversations restores the other draft");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Require(reopened.ReadComposerDraft(owner.ThreadId) == joined &&
                reopened.ReadComposerDraft(other.ThreadId) == "independent" && reopened.ReadComposerQueue().Count == 0 &&
                reopened.GetThread(owner.ThreadId)!.Turns.Count == 0 && reopened.GetThread(other.ThreadId)!.Turns.Count == 0,
                "the exact outgoing draft persisted without submitting or queuing either conversation");

            bool Joined() => editor.Text == joined && vm.ComposerText == joined && editor.IsFocused &&
                editor.CaretIndex == 4 && editor.SelectionStart == editor.SelectionEnd;
            void At(int index)
            {
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = index;
                Require(editor.IsFocused && editor.CaretIndex == index && !vm.IsComposerMenuOpen, "the intended caret owns the key");
            }
            void Back(RawInputModifiers modifiers)
            {
                window!.KeyPress(Key.Back, modifiers, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, modifiers, PhysicalKey.Backspace, null);
                Pump(90);
            }
            void Undo()
            {
                window!.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                Pump(90);
                Require(editor.Text == original && vm.ComposerText == original, "a single native Undo restores both line endings");
            }
            void Replace(string text)
            {
                editor.SelectAll();
                window!.KeyTextInput(text);
                Pump(80);
                Require(editor.Text == text && vm.ComposerText == text, "the editor owns the exact authored draft");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }
}
