using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 composer-code-block.test.ts:88. No provider, even on the original send path.
    internal static void NativeComposerTypedCloser()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prefix = "```ts\nconst a = 1\n";
        const string closed = prefix + "```";
        const string result = closed + "\nexplain this";
        var root = Directory.CreateTempSubdirectory("lc-typed-closer-");
        try
        {
            var db = Path.Combine(root.FullName, "draft.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var first = store.CreateThread("fixture", "Fixture", "First", Selection);
            var other = store.CreateThread("fixture", "Fixture", "Second", Selection);
            store.WriteComposerDraft(other.ThreadId, closed);
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var attempts = new List<(string? Id, string Text, string? Action)>();
            var capture = new AsyncRelayCommand<string?>(action =>
            {
                attempts.Add((vm.ActiveThread?.ThreadId, vm.ComposerText, action));
                return Task.CompletedTask;
            });
            var original = vm.SendPromptCommand;
            typeof(MainWindowViewModel).GetFields(hidden).Single(f => ReferenceEquals(f.GetValue(vm), original))
                .SetValue(vm, capture);
            Require(ReferenceEquals(vm.SendPromptCommand, capture), "the real send route terminates at the local recorder");
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 500, Content = composer };
            try
            {
                window.Show();
                Pump(160);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Require(editor.Focus() && string.IsNullOrEmpty(editor.Text), "the first draft is empty and focused");
                window.KeyTextInput("```ts");
                Enter(RawInputModifiers.Shift);
                window.KeyTextInput("const a = 1");
                Enter(RawInputModifiers.Shift);
                TypeCloser();
                Enter();
                Require(attempts.Count == 0 && AtEnd(closed + "\n"),
                    $"the typed fence must open prose before submit: calls={attempts.Count}, unchanged={editor.Text == closed}");
                window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                WaitFor(() => editor.Text == closed && vm.ComposerText == closed, "one Undo removes only the prose break");

                ResetAndClose();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Enter();
                Require(AtEnd(closed + "\n") && attempts.Count == 0, "holding Enter cannot send or create a second break");
                window.KeyTextInput("explain this");
                Pump(90);
                var lines = TranscriptMarkdown.SplitLines(vm.ComposerText);
                var line = 0;
                Require(AtEnd(result) && TranscriptMarkdown.ReadFenceBlock(lines, ref line) is
                    { Language: "ts", Text: "const a = 1", IsClosed: true } && line == 3 && lines.Length == 4 &&
                    lines[line] == "explain this", "the explanation sits outside the original TypeScript block");
                vm.SelectThreadCommand.Execute(other);
                WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && editor.Text == closed,
                    "the second draft restores a literal fence");
                using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                    Require(reopened.ReadComposerDraft(first.ThreadId) == result && attempts.Count == 0 &&
                        reopened.ReadComposerDraft(other.ThreadId) == closed && reopened.ReadComposerQueue().Count == 0 &&
                        reopened.GetThread(first.ThreadId)!.Turns.Count == 0 && reopened.GetThread(other.ThreadId)!.Turns.Count == 0,
                        "the complete explanation persisted unsent and the independent draft did not change");

                FocusEnd();
                ExpectSend("a restored closing line is not a typing gesture");
                vm.ComposerText = "";
                Pump(70);
                FocusEnd();
                window.Clipboard!.SetTextAsync(closed).GetAwaiter().GetResult();
                editor.Paste();
                WaitFor(() => editor.Text == closed && vm.ComposerText == closed, "the exact closed fence was pasted");
                FocusEnd();
                ExpectSend("pasting completed code keeps the configured Enter");

                ResetAndClose();
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
                FocusEnd();
                ExpectSend("a caret round-trip cancels the gesture");
                ResetAndClose();
                var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "组合";
                try
                {
                    var key = new KeyEventArgs { Key = Key.Enter };
                    typeof(Composer).GetMethod("HandleInputKey", hidden)!.Invoke(composer, [editor, key]);
                    Require(!key.Handled && attempts.Count == 0 && editor.Text == closed,
                        "the platform retains composition Enter even after the last marker");
                }
                finally
                {
                    presenter.PreeditText = "";
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }

                ResetAndClose();
                vm.SelectThreadCommand.Execute(first);
                WaitFor(() => vm.ActiveThread?.ThreadId == first.ThreadId && editor.Text == result, "return to the first draft");
                vm.SelectThreadCommand.Execute(other);
                WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && editor.Text == closed, "revisit exactly the same bytes");
                FocusEnd();
                ExpectSend("a completed gesture is not restored with the same draft");
                // Sending trims the leading newline; the editor's bounded fence scan must not.
                const int limit = ComposerSubmissionValidator.ProviderTurnLimit;
                var body = string.Concat(Enumerable.Repeat("//" + new string('a', 97) + "\n", 1199));
                var longPrefix = "\n```ts\n" + body + "//" + new string('b', 88) + "\n";
                var longClosed = longPrefix + "```";
                var accepted = ComposerSubmissionValidator.ValidateProviderTurn(longClosed);
                Require(longClosed.Length == limit + 1 && accepted.StartsProviderTurn && accepted.InputLength == limit,
                    "the raw fence is over the editor limit but the normalized payload could submit");
                vm.ComposerText = longPrefix;
                Pump(70);
                FocusEnd();
                for (var i = 0; i < 3; i++) window.KeyTextInput("`");
                Pump(60);
                Require(AtEnd(longClosed) && !vm.IsComposerMenuOpen && attempts.Count == 0,
                    "the same three markers were typed after the oversized draft");
                vm.AttachmentFeedback = "";
                Enter();
                Require(AtEnd(longClosed) && attempts.Count == 0 &&
                    vm.AttachmentFeedback.Contains("120000", StringComparison.Ordinal),
                    "exhausting the fence parser budget preserves the draft and reports the limit without submitting");
                vm.AttachmentFeedback = "";

                var chat = vm.Settings.VisibleGroups.SelectMany(g => g.Pages).Single(p => p.Name == "Chat");
                chat.Cards.SelectMany(c => c.Rows).Single(r => r.Name == "发送消息").Value = "⌘Enter";
                ResetAndClose();
                ExpectSend("an explicit modifier shortcut still submits instead of inserting prose", mod);
                Require(store.ReadComposerQueue().Count == 0 && store.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                    store.GetThread(other.ThreadId)!.Turns.Count == 0, "the command captures never created a turn or queued prompt");

                void TypeCloser()
                {
                    Require(AtEnd(prefix), "the caret is at the start of the open block's next line");
                    for (var i = 0; i < 3; i++) window.KeyTextInput("`");
                    Pump(60);
                    Require(AtEnd(closed) && !vm.IsComposerMenuOpen && attempts.Count == 0,
                        "the exact closing delimiter was typed one marker at a time");
                }

                void ResetAndClose()
                {
                    vm.ComposerText = prefix;
                    Pump(70);
                    FocusEnd();
                    TypeCloser();
                }

                void FocusEnd()
                {
                    Pump(55);
                    Require(editor.Focus(), "the main composer regains keyboard focus");
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text?.Length ?? 0;
                }

                bool AtEnd(string text) => editor.Text == text && vm.ComposerText == text && editor.IsFocused &&
                    editor.SelectionStart == text.Length && editor.SelectionEnd == text.Length && editor.CaretIndex == text.Length;

                void Enter(RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
                    Pump(75);
                }

                void ExpectSend(string reason, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    Enter(modifiers);
                    Require(attempts.Count == 1 && attempts[0] == (other.ThreadId, closed, null) &&
                        editor.Text == closed && vm.ComposerText == closed, reason);
                    attempts.Clear();
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
