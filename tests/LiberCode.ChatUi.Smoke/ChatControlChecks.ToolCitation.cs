using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ToolCitation()
    {
        const string activityId = "fixture:file-edit:one";
        const string privateFixture = "PRIVATE-TITLE-NOT-FOR-QUOTE";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Quote steps", Selection);
        engine.AppendTurn(thread.ThreadId, "Inspect", "Fixture answer", Selection,
            [new TurnActivityItem(activityId, ActivityKind.FileEdit, privateFixture, "PRIVATE-DETAIL-NOT-FOR-QUOTE", Time)],
            workLog: MakeWork(0));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 820, Height = 610, Content = timeline };
        window.Show();
        try
        {
            Pump(250);
            var turn = vm.ActiveTurns.Single();
            if (!turn.ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), settleMs: 330);
            var quote = timeline.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("workCiteButton"));
            Click(window, quote);
            var reply = vm.ReplyDraft ?? throw new InvalidOperationException("tool quote did not prepare a draft reference");
            Require(reply.ActivityId == activityId && reply.TurnId == turn.Record.TurnId &&
                !reply.Excerpt.Contains("PRIVATE", StringComparison.Ordinal),
                "quoted step keeps the exact identity but excludes raw tool title and detail");
            Require(vm.ComposerText.Length == 0 && engine.GetThread(thread.ThreadId)?.Turns.Count == 1,
                "quoting an activity never sends or writes new prompt text");

            turn.IsWorkExpanded = false;
            Pump(250);
            vm.OpenReplySourceCommand.Execute(reply);
            WaitFor(() => timeline.GetVisualDescendants().OfType<Control>().Any(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("workCitationTarget") &&
                control.DataContext is TurnActivityViewModel row && row.Item.Id == activityId),
                "return to source reveals the original concrete tool row");
            vm.OpenReplySourceCommand.Execute(reply with { ActivityId = "removed-id" });
            Require(vm.AttachmentFeedback.Length > 0 && vm.ReplyDraft?.ActivityId == activityId,
                "missing step gives feedback and does not replace the original draft reference");
        }
        finally { window.Close(); }
        Console.WriteLine("Tool citation: real step action / safe excerpt / exact source / stale match");
    }
}
