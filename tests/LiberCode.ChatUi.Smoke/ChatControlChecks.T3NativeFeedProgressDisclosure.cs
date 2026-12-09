using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 packages/client-runtime/src/work-log/threadFeed.test.ts:978,1057.
    internal static void T3NativeFeedProgressDisclosure()
    {
        foreach (var includeStep in new[] { false, true })
        {
            const string note = "Synthetic interim observation.";
            const string answer = "Synthetic final answer.";
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Offline progress disclosure", Selection);
            var workspace = CreateT3UiWorkspace(engine, thread);
            TurnActivityItem[] history = includeStep
                ? [new("fixture-step", ActivityKind.Reasoning, "Fixture observation", "Inert history", Time)]
                : [];
            var turn = new ChatTurnViewModel(new("disclosure-turn", "Fixture prompt.", answer, "Fixture", "Offline",
                "", Time, history, [], Execution: new(Selection, null, null),
                WorkLog: new(Time, 1000, [new(history.Length, note, Time)], answer)));
            workspace.ActiveTurns.Add(turn);

            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 850, Height = 560, Content = timeline };
            window.Show();
            try
            {
                Pump(320);
                var log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>()
                    .Single(view => ReferenceEquals(view.DataContext, turn));
                var header = log.FindControl<Button>("TurnWorkHeader")!;
                MarkdownBody Final() => timeline.GetVisualDescendants().OfType<MarkdownBody>()
                    .Single(body => body.IsEffectivelyVisible && body.SourceText == answer);
                bool ShowsProgress() => log.GetVisualDescendants().OfType<MarkdownBody>()
                    .Any(body => body.IsEffectivelyVisible && body.SourceText == note);

                var originalAnswer = Final();
                Require(header.IsEffectivelyVisible && !ShowsProgress(),
                    "settled progress starts folded even when the turn had no activity");
                Click(window, header, 270);
                Require(ShowsProgress() && ReferenceEquals(originalAnswer, Final()),
                    "opening the work fold reveals progress without replacing the final answer");
                Click(window, header, 270);
                Require(!ShowsProgress() && ReferenceEquals(originalAnswer, Final()),
                    "closing the work fold hides progress again without hiding the final answer");
                Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "the fixture uses only local in-memory history projection");
            }
            finally { window.Close(); }
        }
    }
}
