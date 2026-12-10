using System.Reflection;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativePendingQuestionNavigation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var providerCtor = typeof(ProviderUserQuestion).GetConstructors(hidden).Single();
        var questionCtor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        ProviderUserQuestionItem[] prompts =
        [
            new("a", "First", "Write a synthetic note", true, []),
            new("b", "Second", "Select a synthetic option", false, [new("Incremental", "Fixture only")]),
            new("c", "Third", "Keep this one unanswered", true, [])
        ];
        var firstRequest = (ProviderUserQuestion)providerCtor.Invoke(["same-wire-fixture", prompts]);
        var otherRequest = (ProviderUserQuestion)providerCtor.Invoke(["same-wire-fixture", prompts]);
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("question-nav", "Fixture", "First thread", Selection);
        var other = engine.CreateThread(first.ProjectId, "Fixture", "Other thread", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true);
        var cached = (Dictionary<string, ComposerProviderQuestion>)typeof(MainWindowViewModel)
            .GetField("_providerQuestions", hidden)!.GetValue(workspace)!;
        var firstModel = Pending(firstRequest, first.ThreadId);
        var otherModel = Pending(otherRequest, other.ThreadId);
        cached.Add(first.ThreadId, firstModel);
        cached.Add(other.ThreadId, otherModel);

        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 850, Height = 660, Content = composer };
        window.Show();
        try
        {
            workspace.SelectThreadCommand.Execute(other);
            workspace.SelectThreadCommand.Execute(first);
            Pump(150);
            var panel = composer.GetVisualDescendants().OfType<ComposerProviderQuestionPanel>().Single();
            Require(panel.IsEffectivelyVisible && ReferenceEquals(panel.DataContext, firstModel),
                "the real composer displays the selected thread's exact pending question");
            var disabledNext = ButtonFor(firstModel.NextCommand);
            Require(!disabledNext.IsEffectivelyEnabled && !firstModel.CanGoNext,
                "an unanswered native question cannot advance");
            Click(window, disabledNext);
            Require(firstModel.Step == "1 / 3" && firstRequest.IsPending, "the disabled next action cannot advance or answer");

            var input = AnswerBox();
            Require(input.Focus(), "the existing native answer editor can take focus");
            input.Text = "Keep this unsent";
            Pump(60);
            Click(window, ButtonFor(firstModel.NextCommand));
            Click(window, ButtonFor(firstModel.ChooseCommand));
            Click(window, ButtonFor(firstModel.NextCommand));
            Require(firstModel.Step == "3 / 3" && !ButtonFor(firstModel.SubmitCommand).IsEffectivelyEnabled,
                "the native sequence reaches only the next unanswered question and does not submit it");

            workspace.SelectThreadCommand.Execute(other);
            Pump(110);
            Require(ReferenceEquals(panel.DataContext, otherModel) && otherModel.Step == "1 / 3" &&
                otherModel.CustomAnswer == "" && firstRequest.IsPending && otherRequest.IsPending,
                "a separate thread keeps its own request draft even when the request wire ID matches");
            workspace.SelectThreadCommand.Execute(first);
            Pump(110);
            Require(ReferenceEquals(panel.DataContext, firstModel) && firstModel.Step == "3 / 3",
                "returning to the first thread restores the exact cached question and position");
            Click(window, ButtonFor(firstModel.PreviousCommand));
            Require(firstModel.Choices.Single().IsSelected && firstModel.Step == "2 / 3", "the prior option remains selected");
            Click(window, ButtonFor(firstModel.PreviousCommand));
            Require(AnswerBox().Text == "Keep this unsent", "the earlier custom answer is still a draft");

            var clear = typeof(MainWindowViewModel).GetMethod("ClearProviderQuestion", hidden)!;
            Require(clear.Invoke(workspace, [first.ThreadId, otherRequest]) is false &&
                clear.Invoke(workspace, [first.ThreadId, firstRequest]) is true &&
                !cached.ContainsKey(first.ThreadId) && ReferenceEquals(cached[other.ThreadId], otherModel),
                "local cleanup requires exact request identity and leaves the other synthetic draft alone");
            Require(firstRequest.IsPending && otherRequest.IsPending && workspace.ComposerText.Length == 0 &&
                engine.GetThread(first.ThreadId)!.Turns.Count == 0 && engine.GetThread(other.ThreadId)!.Turns.Count == 0,
                "navigation, typing locally and cleanup did not send an answer or dispatch work");

            Button ButtonFor(ICommand command) => panel.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            TextBox AnswerBox() => panel.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
        }
        finally { window.Close(); }

        ComposerProviderQuestion Pending(ProviderUserQuestion request, string threadId) =>
            (ComposerProviderQuestion)questionCtor.Invoke([request, (Func<bool>)(() =>
                workspace.ActiveThread?.ThreadId == threadId && cached.ContainsKey(threadId))]);
    }
}
