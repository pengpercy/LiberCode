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
    internal static void NativeComposerSelectionMarks()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string plain = "say hello now";
        const string code = "say `hello` now";
        const string italic = "say *hello* now";
        var root = Directory.CreateTempSubdirectory("lc-mark-");
        try
        {
            var db = Path.Combine(root.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var first = store.CreateThread("fixture", "Fixture", "Inline code", Selection);
            var second = store.CreateThread("fixture", "Fixture", "Emphasis", Selection);
            store.WriteComposerDraft(first.ThreadId, plain);
            store.WriteComposerDraft(second.ThreadId, plain);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(first.ThreadId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 500, Content = composer };
            try
            {
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                window.Show();
                Pump(160);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Exercise("`", code);
                Require(TranscriptMarkdown.TryReadInlineCode(vm.ComposerText, 4, out var body, out var end) &&
                    body == "hello" && end == 11, "the code span has exactly the selected body and no surrounding prose");
                vm.SelectThreadCommand.Execute(second);
                WaitFor(() => vm.ActiveThread?.ThreadId == second.ThreadId && input.Text == plain, "isolated second draft");
                Exercise("*", italic);
                vm.SelectThreadCommand.Execute(first);
                WaitFor(() => vm.ActiveThread?.ThreadId == first.ThreadId && input.Text == code, "return to exact code draft");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(reopened.ReadFullComposerDraftState(first.ThreadId)?.Body == code &&
                    reopened.ReadFullComposerDraftState(second.ThreadId)?.Body == italic &&
                    reopened.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                    reopened.GetThread(second.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "both marked drafts survive independently without sending or queueing");

                vm.ComposerText = plain;
                SelectHello();
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未上屏";
                try
                {
                    var attempt = typeof(Composer).GetMethod("TryWrapInlineEmphasis", hidden)!;
                    Require(attempt.Invoke(composer, [new TextInputEventArgs { Text = "`" }]) is false &&
                        input.Text == plain && vm.ComposerText == plain, "preedit owns the selection");
                }
                finally { presenter.PreeditText = ""; }
                vm.ComposerText = "```cs\nhello\n```";
                Pump(80);
                input.SelectionStart = 6;
                input.SelectionEnd = 11;
                Require(input.SelectedText == "hello", "a literal fenced word is selected");
                window.KeyTextInput("`");
                Pump(70);
                Require(input.Text == "```cs\n`\n```", "literal code keeps the ordinary native replacement");

                void SelectHello()
                {
                    Pump(80);
                    Require(input.Text == plain && input.Focus(), "plain draft loaded and focused");
                    input.CaretIndex = 9;
                    input.SelectionStart = 4;
                    input.SelectionEnd = 9;
                    Pump(40);
                    Require(input.SelectedText == "hello" && input.IsFocused && !vm.IsComposerMenuOpen,
                        "the five requested characters are selected in the actual input");
                }

                void Exercise(string marker, string expected)
                {
                    SelectHello();
                    window.KeyTextInput(marker);
                    Pump(90);
                    Require(input.Text == expected && vm.ComposerText == expected,
                        "the typed marker must surround hello without replacing the selection");
                    Require(input.SelectionStart == 5 && input.SelectionEnd == 10 && input.SelectedText == "hello",
                        "only the five original characters stay selected");
                    var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.Z, undo, PhysicalKey.Z, "z");
                    window.KeyRelease(Key.Z, undo, PhysicalKey.Z, "z");
                    WaitFor(() => input.Text == plain && vm.ComposerText == plain, "one Undo restores the whole sentence");
                    SelectHello();
                    window.KeyTextInput(marker);
                    Pump(90);
                    Require(vm.ComposerText == expected && input.Text == expected && input.SelectedText == "hello",
                        "a second edit after Undo wraps only once");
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
