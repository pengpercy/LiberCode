using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerThirdEnter()
    {
        // composer-code-block.test.ts:73-81. Keep both the text and the parsed block as witnesses.
        var folder = Directory.CreateTempSubdirectory("libercode-composer-third-enter-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var db = Path.Combine(folder.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", folder.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var first = store.CreateThread("fixture", "Fixture", "Code", Selection);
            var second = store.CreateThread("fixture", "Fixture", "Closed code", Selection);
            const string source = "```\nflush()";
            const string closed = source + "\n```\n";
            const string prose = "explain this";
            const string prefix = "before\n```ts\n  body()";
            const string suffix = "\n````\nold prose";
            store.WriteComposerDraft(first.ThreadId, source);
            store.WriteComposerDraft(second.ThreadId, prefix + suffix);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(first.ThreadId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 820, Height = 450, Content = composer };
            try
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                window.Show();
                Pump(160);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Require(input.Text == source && input.Focus(), "active unsent code draft has keyboard focus");
                Place(source.Length);
                Enter();
                Require(At(source + "\n", source.Length + 1), "the first Enter stays in code");
                Enter();
                var lines = TranscriptMarkdown.SplitLines(vm.ComposerText);
                var index = 0;
                Require(At(source + "\n\n", source.Length + 2) &&
                    TranscriptMarkdown.ReadFenceBlock(lines, ref index) is { IsClosed: false } && index == lines.Length,
                    "two Enters still leave one open code block and no paragraph");

                Enter();
                Require(At(closed, closed.Length),
                    "the third Enter must close the block and move the caret to an empty prose line");
                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, "z");
                Pump(90);
                Require(input.Text == source + "\n\n" && vm.ComposerText == input.Text,
                    "one Undo restores the two unmodified blank lines");
                Place(source.Length + 2);
                Enter();
                Require(At(closed, closed.Length), "a new Enter after Undo exits exactly once");
                window.KeyTextInput(prose);
                Pump(90);
                lines = TranscriptMarkdown.SplitLines(vm.ComposerText);
                index = 0;
                Require(At(closed + prose, closed.Length + prose.Length) &&
                    TranscriptMarkdown.ReadFenceBlock(lines, ref index) is { Text: "flush()", IsClosed: true } &&
                    index == 3 && lines.Length == 4 && lines[index] == prose,
                    "only flush() is code; subsequent typing starts a new paragraph");

                vm.SelectThreadCommand.Execute(second);
                WaitFor(() => vm.ActiveThread?.ThreadId == second.ThreadId && input.Text == prefix + suffix,
                    "the new draft opens after the outgoing save");
                Pump(100);
                Require(input.Focus(), "the second editor is focused");
                Place(prefix.Length);
                Enter();
                Enter();
                var blank = prefix + "\n  \n  ";
                Require(At(blank + suffix, blank.Length), "both indented lines precede the existing longer closer");

                // Offer Enter to the real composer handler without a platform fallback inserting text.
                var handle = typeof(Composer).GetMethod("HandleInputKey", hidden)!;
                void ExpectDeferred(string owner)
                {
                    var args = new KeyEventArgs { Key = Key.Enter };
                    handle.Invoke(composer, [input, args]);
                    Require(!args.Handled && input.Text == blank + suffix && vm.ComposerText == input.Text,
                        owner + " must not trigger a structured edit");
                }
                input.SelectionStart = blank.Length - 1;
                input.SelectionEnd = blank.Length;
                Require(input.SelectionStart != input.SelectionEnd, "the terminal space is selected");
                ExpectDeferred("selection");
                Place(blank.Length);
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未确认";
                try { ExpectDeferred("native preedit"); }
                finally { presenter.PreeditText = ""; }
                Require(vm.ComposerSuggestions.Count == 0, "no external suggestions are needed");
                vm.IsComposerMenuOpen = true;
                try { ExpectDeferred("open suggestion menu without a match"); }
                finally { vm.IsComposerMenuOpen = false; }

                Place(blank.Length);
                Enter();
                var after = prefix + "\n````\n";
                Require(At(after + "\nold prose", after.Length),
                    "the existing closer stays verbatim with a new paragraph before the following prose");
                window.KeyTextInput(prose);
                Pump(90);
                var result = after + prose + "\nold prose";
                Require(At(result, after.Length + prose.Length), "typing does not overwrite following text");
                vm.SelectThreadCommand.Execute(first);
                WaitFor(() => vm.ActiveThread?.ThreadId == first.ThreadId && input.Text == closed + prose,
                    "the first draft remains isolated");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(reopened.ReadFullComposerDraftState(first.ThreadId)?.Body == closed + prose &&
                    reopened.ReadFullComposerDraftState(second.ThreadId)?.Body == result &&
                    reopened.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                    reopened.GetThread(second.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "both exact draft bodies persisted without submitting or queueing");

                void Place(int caret) => input.CaretIndex = input.SelectionStart = input.SelectionEnd = caret;
                bool At(string text, int caret) => input.Text == text && vm.ComposerText == text && input.IsFocused &&
                    input.CaretIndex == caret && input.SelectionStart == caret && input.SelectionEnd == caret;
                void Enter()
                {
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(90);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
