using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFailedTrailingCommandDisclosure()
    {
        const TurnActivityLifecycle completed = TurnActivityLifecycle.Completed;
        const TurnActivityLifecycle running = TurnActivityLifecycle.Running;
        const TurnActivityLifecycle failed = TurnActivityLifecycle.Failed;
        TurnActivityLifecycle[][] cases =
        [
            [running], [failed], [running, running], [failed, failed], [failed, running],
            [failed, completed], [completed, running], [completed, completed], [failed, completed, completed]
        ];
        foreach (var states in cases)
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Offline failed tail", Selection);
            var front = new TurnActivityItem("command-before", ActivityKind.Command, "Recorded first command", "",
                Time, Lifecycle: completed) with { CommandExitCode = 0 };
            var trailing = states.Select((state, index) => new TurnActivityItem("trailing-" + index,
                ActivityKind.Command, "Recorded trailing command " + index, "", Time, Lifecycle: state)
                with { CommandExitCode = state == running ? null : state == failed ? 1 : 0 }).ToArray();
            var activity = trailing.Prepend(front).ToArray();
            const string progress = "Checking the synthetic fixture.";
            const string answer = "Partial recorded answer.";
            var saved = engine.AppendTurn(thread.ThreadId, "Recorded task", answer, Selection, activities: activity,
                execution: new(Selection, null, null, Status: ThreadStatus.Failed),
                workLog: new(Time, 1800, [new(1, progress, Time)], answer));
            var workspace = CreateT3UiWorkspace(engine, engine.GetThread(thread.ThreadId)!);
            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 840, Height = 1050, Content = timeline };
            window.Show();
            try
            {
                WaitFor(() => timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view =>
                    view.DataContext is ChatTurnViewModel item && item.Record.TurnId == saved.TurnId),
                    "actual recorded failed turn was reloaded into the mounted timeline");
                var log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Single(view =>
                    view.DataContext is ChatTurnViewModel item && item.Record.TurnId == saved.TurnId);
                var vm = (ChatTurnViewModel)log.DataContext!;
                var header = log.FindControl<Button>("TurnWorkHeader")!;
                var nonCompleted = trailing.Where(activity => activity.Lifecycle != completed).Select(activity => activity.Id).ToArray();
                var completePair = states.Zip(states.Skip(1)).Any(pair => pair.First == completed && pair.Second == completed);
                var completedPairIds = trailing.Where(activity => activity.Lifecycle == completed).Select(activity => activity.Id).ToArray();
                var all = activity.Select(activity => activity.Id).ToArray();
                Require(vm.ShowTerminalStatus && Terminal() is not null,
                    "the actual mounted recorded failed turn has a visible terminal result");
                Require(header.IsEffectivelyVisible && Commands().SequenceEqual(nonCompleted),
                    "W1039 red: collapsed recorded failed turn must retain its standalone unresolved trailing commands.");
                Require(Groups().Length == 0 && FailureFollowsCommands(), "collapsed failed turn never folds or reorders terminal evidence");
                OpenAndCheck();

                Click(window, header, 100);
                WaitFor(() => Commands().SequenceEqual(nonCompleted), "outer fold restores only unresolved trailing commands");
                var newer = engine.AppendTurn(thread.ThreadId, "New recorded task", "A newer completed result.", Selection,
                    execution: new(Selection, null, null, Status: ThreadStatus.Completed));
                workspace.ActiveThread = engine.GetThread(thread.ThreadId)!;
                WaitFor(() => timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view =>
                    view.DataContext is ChatTurnViewModel item && item.Record.TurnId == saved.TurnId),
                    "the old failed turn is still mounted after real thread revision");
                log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Single(view =>
                    view.DataContext is ChatTurnViewModel item && item.Record.TurnId == saved.TurnId);
                vm = (ChatTurnViewModel)log.DataContext!;
                header = log.FindControl<Button>("TurnWorkHeader")!;
                WaitFor(() => workspace.ActiveTurns.Count == 2 && Commands().SequenceEqual(nonCompleted),
                    "later completed activity does not move or suppress the previously failed turn's tail");
                Require(Groups().Length == 0 && FailureFollowsCommands(), "older failed terminal evidence keeps its position");
                OpenAndCheck();
                Require(engine.GetThread(thread.ThreadId)!.Turns.Select(turn => turn.TurnId)
                    .SequenceEqual(new[] { saved.TurnId, newer.TurnId }),
                    "display changes neither stored turn order nor activity receipts");

                void OpenAndCheck()
                {
                    header.BringIntoView();
                    Pump(80);
                    Click(window, header, 100);
                    var folded = completePair ? all.Except(completedPairIds, StringComparer.Ordinal).ToArray() : all;
                    WaitFor(() => Commands().SequenceEqual(folded) && Groups().Length == (completePair ? 1 : 0),
                        "outer disclosure presents every singleton in order; only adjacent completed pair can fold");
                    if (completePair)
                    {
                        var group = Groups().Single();
                        Require(group.DataContext is TurnActivityGroupViewModel grouped && !grouped.IsExpanded &&
                            grouped.Entries.Select(entry => entry.Item.Id).SequenceEqual(completedPairIds),
                            "the exact two completed tail commands are behind the real group heading");
                        group.BringIntoView();
                        Pump(80);
                        Click(window, group, 100);
                    }
                    WaitFor(() => Commands().SequenceEqual(all) && FailureFollowsCommands(),
                        "actual expanded UI shows the first command then every tail entry, terminal failure after them");
                    if (completePair)
                    {
                        var group = Groups().Single();
                        group.BringIntoView();
                        Pump(70);
                        Click(window, group, 100);
                        WaitFor(() => Commands().SequenceEqual(folded), "closing only the inner group leaves the outer turn expanded");
                    }
                }

                Button[] Groups() => log.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader")).ToArray();
                TextBlock? Terminal() => log.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
                    text.IsEffectivelyVisible && text.Text == vm.TerminalStatusLabel);
                Control[] CommandRows() => log.GetVisualDescendants().OfType<Control>().Where(control =>
                    control.IsEffectivelyVisible && control.Bounds.Height > 0 &&
                    (control.Classes.Contains("workStep") || control.Classes.Contains("workStatic")) &&
                    control.DataContext is TurnActivityViewModel { IsCommand: true }).OrderBy(Y).ToArray();
                string[] Commands() => CommandRows().Select(control => ((TurnActivityViewModel)control.DataContext!).Item.Id).ToArray();
                double Y(Control row) => row.TranslatePoint(default, log)?.Y ?? double.NaN;
                bool FailureFollowsCommands() => Terminal() is { } status && CommandRows().All(row => Y(row) < Y(status));
            }
            finally { window.Close(); }
        }
        Console.WriteLine("Native failed tail: nine stored status vectors, real turn/group disclosures, preserved order after newer turn.");
    }
}
