using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void QuestionCollapse()
    {
        var option = new ProviderUserQuestionOption("Primary", "Synthetic first choice");
        ProviderUserQuestionItem[] prompts =
        [
            new("a", "First", "Choose a direction", false, [option, new("Alternate", "Synthetic alternative")]),
            new("b", "Second", "Add a local note", true, [option])
        ];
        var providerCtor = typeof(ProviderUserQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var modelCtor = typeof(ComposerProviderQuestion).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var refresh = typeof(ComposerProviderQuestion).GetMethod("RefreshAvailability", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var request = NewRequest();
        ProviderUserQuestion? owned = request;
        var model = NewModel(request);
        var panel = new ComposerProviderQuestionPanel { DataContext = model };
        var window = new Window { Width = 530, Height = 450, Content = panel };
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Question disclosure", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread, ComposerText = "Unsent ordinary draft", ProviderQuestion = model
        };

        window.Show();
        try
        {
            Pump(120);
            var toggle = panel.FindControl<Button>("QuestionDisclosureButton")!;
            var body = panel.FindControl<StackPanel>("QuestionBody")!;
            var expandedHeight = panel.DesiredSize.Height;
            Require(!model.IsCollapsed && body.IsEffectivelyVisible && toggle.Content as string is "收起问题" or "Collapse question",
                "provider question starts expanded with an explicitly labeled local disclosure");
            Click(window, ButtonFor(model.ChooseCommand));
            Click(window, ButtonFor(model.NextCommand));
            var input = panel.GetVisualDescendants().OfType<TextBox>().Single();
            input.Text = "Retain only this ephemeral answer";
            Pump(100);
            Require(model.CanSubmit && request.IsPending && model.Step.StartsWith("2", StringComparison.Ordinal),
                "option and custom answer exist as drafts before collapse");

            Click(window, toggle);
            Require(model.IsCollapsed && !body.IsEffectivelyVisible && !body.IsEffectivelyEnabled &&
                toggle.Content as string is "展开问题" or "Expand question" && panel.DesiredSize.Height < expandedHeight,
                "pointer collapse leaves a compact pending-question surface");
            Require(!model.ChooseCommand.CanExecute(model.Choices[0]) && !model.PreviousCommand.CanExecute(null) &&
                !model.SubmitCommand.CanExecute(null) && !workspace.CanSendActiveFollowUp,
                "collapsed choices and submit are disabled without resuming normal composer send");
            model.CustomAnswer = "Stale edit from hidden editor";
            model.SubmitCommand.Execute(null);
            workspace.SendPromptCommand.Execute(null);
            Require(toggle.Focus(), "keyboard can reach the visible disclosure");
            window.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            window.KeyRelease(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            Pump(110);
            Require(request.IsPending && model.CustomAnswer == "Retain only this ephemeral answer" &&
                workspace.ComposerText == "Unsent ordinary draft" && engine.GetThread(thread.ThreadId)?.Turns.Count == 0,
                "hidden digit, direct submit and ordinary send do not answer, dispatch or alter either draft");

            ActivateToggleByKeyboard();
            Require(!model.IsCollapsed && body.IsEffectivelyVisible && model.CustomAnswer == "Retain only this ephemeral answer" &&
                model.CanSubmit && request.IsPending, "keyboard reopen retains exact current question and its previously typed answer");
            Click(window, ButtonFor(model.PreviousCommand));
            Require(model.Choices[0].IsSelected && model.Step.StartsWith("1", StringComparison.Ordinal),
                "reopening and going back retains the earlier choice too");

            Click(window, toggle);
            owned = null;
            Require(request.TryCancel(), "fixture retires the old request without the disclosure command doing so");
            refresh.Invoke(model, null);
            Pump(100);
            Require(!toggle.IsEffectivelyEnabled && !model.ToggleQuestionCommand.CanExecute(null), "retired request cannot be reopened");
            model.ToggleQuestionCommand.Execute(null);
            Require(model.IsCollapsed, "direct stale disclosure command does not revive old request");

            var next = NewRequest(); // Same transport ID; distinct immutable request object.
            owned = next;
            var replacement = NewModel(next);
            workspace.ProviderQuestion = replacement;
            panel.DataContext = replacement;
            Pump(110);
            model.ToggleQuestionCommand.Execute(null);
            model.ChooseCommand.Execute(model.Choices[0]);
            Require(!replacement.IsCollapsed && body.IsEffectivelyVisible && replacement.CustomAnswer.Length == 0 &&
                replacement.Choices.All(choice => !choice.IsSelected) && next.IsPending,
                "a replacement with the same wire ID never inherits stale collapse, choices or answers");

            var multi = (ProviderUserQuestion)providerCtor.Invoke(["multi-wire-id", new ProviderUserQuestionItem[]
            {
                new("m", "Multiple", "Choose both", false, [option, new("Alternate", "Second")], Multiple: true),
                new("s", "Single", "Pick one", false, [option, new("Alternate", "Second")]),
            }]);
            owned = multi;
            var multiModel = NewModel(multi);
            workspace.ProviderQuestion = multiModel;
            panel.DataContext = multiModel;
            Pump(100);
            var options = panel.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, multiModel.ChooseCommand)).ToArray();
            Require(options.Length == 2 && multiModel.Choices.All(choice => choice.IsMultiple),
                "native multi-select surfaces both selectable options");
            Click(window, options[1]);
            Click(window, options[0]);
            Require(multiModel.Choices.All(choice => choice.IsSelected), "clicking two options in a multi-question retains both");
            Click(window, options[1]);
            Require(multiModel.Choices[0].IsSelected && !multiModel.Choices[1].IsSelected, "clicking a selected option toggles only that option");
            Click(window, ButtonFor(multiModel.NextCommand));
            var singleChoices = panel.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, multiModel.ChooseCommand)).ToArray();
            Click(window, singleChoices[0]);
            Click(window, singleChoices[1]);
            Require(!multiModel.Choices[0].IsSelected && multiModel.Choices[1].IsSelected &&
                multiModel.Choices.All(choice => !choice.IsMultiple), "single-select panel still replaces the choice and has no checkboxes");
            Click(window, ButtonFor(multiModel.PreviousCommand));
            Require(multiModel.Choices[0].IsSelected && !multiModel.Choices[1].IsSelected && multi.IsPending,
                "returning to a multi-question restores its exact selection without auto-submitting");

            using var fixture = System.Text.Json.JsonDocument.Parse("""
                {"questions":[{"header":"Fixture","question":"Attach the selected file",
                "options":[],"custom":true}]}
                """);
            var spool = Directory.CreateTempSubdirectory("libercode-question-card-");
            try
            {
                var parse = typeof(ProviderUserQuestion).GetMethod("TryParseOpenCode", BindingFlags.Static | BindingFlags.NonPublic)!;
                object?[] parameters = ["files-wire-id", fixture.RootElement, null, spool.FullName];
                Require(parse.Invoke(null, parameters) is true && parameters[2] is ProviderUserQuestion,
                    "owned OpenCode wire question produces a file-capable card");
                owned = (ProviderUserQuestion)parameters[2]!;
                var attachmentModel = NewModel(owned);
                panel.DataContext = attachmentModel;
                workspace.ProviderQuestion = attachmentModel;
                Pump(100);
                var picker = panel.FindControl<Button>("QuestionAttachmentPicker")!;
                Require(picker.IsEffectivelyVisible && picker.IsEffectivelyEnabled && !attachmentModel.CanSubmit,
                    "owned pending question shows its own file picker, not the ordinary composer attachment control");

                ImportPickedFile("remove-me.txt");
                var remove = panel.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "RemoveQuestionAttachmentButton" && button.IsEffectivelyVisible);
                remove.BringIntoView();
                Pump(50);
                Click(window, remove);
                Require(attachmentModel.Attachments.Count == 0 && !attachmentModel.CanSubmit,
                    "actual remove button removes only the current question attachment");

                ImportPickedFile("chosen.txt");
                Require(attachmentModel.CanSubmit && owned.IsPending &&
                    workspace.ComposerText == "Unsent ordinary draft" && engine.GetThread(thread.ThreadId)?.Turns.Count == 0,
                    "attachment-only answer is ready without dispatching a message or changing the composer");
                Click(window, ButtonFor(attachmentModel.SubmitCommand));
                Require(!owned.IsPending, "actual submit button accepts the exact question attachment once");

                void ImportPickedFile(string name)
                {
                    // Headless's native picker cannot produce a file; run the same
                    // selection token and post-picker stream import used by the real handler.
                    var begin = typeof(ComposerProviderQuestion).GetMethod("BeginAttachmentPick", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var add = typeof(ComposerProviderQuestion).GetMethod("AddPickedAttachmentAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var end = typeof(ComposerProviderQuestion).GetMethod("EndAttachmentPick", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var token = begin.Invoke(attachmentModel, null)!;
                    using var source = new MemoryStream("selected fixture bytes"u8.ToArray());
                    var importing = (Task)add.Invoke(attachmentModel, [token, name, source])!;
                    var deadline = System.Diagnostics.Stopwatch.StartNew();
                    while (!importing.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(4)) Pump(15);
                    Require(importing.IsCompleted, "the picked stream was copied");
                    importing.GetAwaiter().GetResult();
                    end.Invoke(attachmentModel, [token]);
                    Pump(80);
                }
            }
            finally { spool.Delete(recursive: true); }

            Button ButtonFor(System.Windows.Input.ICommand command) =>
                panel.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));

            void ActivateToggleByKeyboard()
            {
                Require(toggle.Focus(), "focus local disclosure");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(100);
            }
        }
        finally
        {
            window.Close();
        }

        Console.WriteLine("Question disclosure: pointer collapse / keyboard reopen / retained drafts / stale request blocked");
        ProviderUserQuestion NewRequest() => (ProviderUserQuestion)providerCtor.Invoke(["same-wire-id", prompts]);
        ComposerProviderQuestion NewModel(ProviderUserQuestion source) =>
            (ComposerProviderQuestion)modelCtor.Invoke([source, (Func<bool>)(() => ReferenceEquals(owned, source))]);
    }
}
