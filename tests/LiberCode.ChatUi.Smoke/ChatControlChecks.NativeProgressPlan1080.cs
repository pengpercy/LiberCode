using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFeed.test.ts:1080 no-subagent slice, and :1057 short
    // progress guard. All messages are inert saved local fixture records.
    internal static void NativeProgressPlan1080()
    {
        const string prompt = "Run checks";
        const string substantive = "Round 2 scope covers the fold guard in client-runtime, the web and mobile timeline mappers, and the ACP closing-segment narration filter. Both reviewers get the same brief before we open the pull request.";
        const string final = "Both reviewers approved.";
        const string shortProgress = "The result is ready.";
        const string shortFinal = "Done";
        using var temp = new TempInspectorFindDirectory();
        var database = Path.Combine(temp.Root.FullName, "plan.sqlite");
        using var db = new SqliteOrchestrationEngine(database);
        var past = new TurnActivityItem("completed-work", ActivityKind.Command, "Recorded fixture work", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        var ordinary = Save("Ordinary plan", substantive, final, [], includeBlank: true);
        var shortOnly = Save("Ordinary short progress", shortProgress, shortFinal, [], includeBlank: false);
        var mixed = Save("Mixed recorded work", substantive, final, [past], includeBlank: true);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(db, staticPreview: true);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1000, Height = 800, Content = timeline };
        try
        {
            window.Show(); window.Activate();
            // Real mounted old behavior must still pass for short no-tool
            // notes and ordinary mixed activity/progress before the target.
            CheckFold(shortOnly, shortProgress, shortFinal);
            CheckFold(mixed, substantive, final);
            Require(Intact(ordinary) && Intact(shortOnly) && Intact(mixed),
                "all exact saved local progress and final text survives prior real disclosure controls");
            Console.WriteLine("Native progress-plan 1080 controls: exact short no-tool and mixed-work folds physically open and close, saved source unchanged.");

            var (turn, log, header) = Mount(ordinary, final);
            Require(turn.Record.Activities.Count == 0 && !turn.IsLive && !turn.Record.IsInherited &&
                turn.Record.Execution?.Status == ThreadStatus.Completed &&
                turn.Record.WorkLog is { } savedWork &&
                savedWork.ProgressMessages.Select(p => p.Markdown).SequenceEqual([substantive, "   "]) &&
                savedWork.FinalMarkdown == final && Intact(ordinary) &&
                Bodies().Count(body => body.SourceText == final) == 1 &&
                !Bodies().Any(body => string.IsNullOrWhiteSpace(body.SourceText)),
                "exact ordinary persisted completed no-activity record and mounted final/user controls are real, blank reply absent");
            Console.WriteLine("Native progress-plan 1080 preflight: exact persisted ordinary no-work plan, final and blank receipt; mounted user/final; blank absent.");

            // No preceding target disclosure interaction: the default view
            // must already show the substantive reply and final in order.
            var visible = Bodies();
            if (header.IsEffectivelyVisible && turn.ShowWorkHeader && !turn.ShowWorkDetails &&
                visible.Select(body => body.SourceText).SequenceEqual([final]))
                Console.WriteLine("Native progress-plan 1080 old outcome: exact saved substantive reply remains hidden behind the completed work header while the thin final is mounted.");
            Require(!header.IsEffectivelyVisible && !turn.ShowWorkHeader &&
                visible.Select(body => body.SourceText).SequenceEqual([substantive, final]) &&
                log.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                    body.IsEffectivelyVisible && body.Bounds.Height > 0 && body.SourceText == substantive),
                "Native progress-plan 1080 regression: ordinary substantive reply before a thin sign-off must remain visible without a work fold");
            Require(Intact(ordinary) && Intact(shortOnly) && Intact(mixed) &&
                observer.ReadComposerQueue().Count == 0,
                "passive progress presentation changes neither saved messages nor any queued work");
            Console.WriteLine("Native progress-plan 1080 accepted: substantive plan then final displayed without disclosure, blank absent and SQLite records unchanged.");
        }
        finally { window.Close(); }

        (string Id, ChatTurnRecord Record) Save(string title, string note, string answer,
            TurnActivityItem[] activities, bool includeBlank)
        {
            var thread = db.CreateThread("fixture-1080", "Fixture", title, Selection);
            TurnProgressMessage[] progress = includeBlank
                ? [new(0, note, "2026-06-20T00:00:01.500Z"), new(activities.Length, "   ", "2026-06-20T00:00:04.000Z")]
                : [new(0, note, "2026-06-20T00:00:02.000Z")];
            var record = db.AppendTurn(thread.ThreadId, prompt, note + "\n\n" + answer, Selection, activities,
                execution: new(Selection, null, null, Status: ThreadStatus.Completed),
                workLog: new("2026-06-20T00:00:01.000Z", 2000, progress, answer,
                    AssistantUpdatedAt: "2026-06-20T00:00:03.000Z"));
            return (thread.ThreadId, record);
        }

        bool Intact((string Id, ChatTurnRecord Record) fixture)
        {
            var current = observer.GetThread(fixture.Id);
            if (current is null || current.Turns.Count != 1) return false;
            var actual = current.Turns[0];
            var expected = fixture.Record;
            return actual.TurnId == expected.TurnId && actual.UserMessage == prompt &&
                actual.AssistantMarkdown == expected.AssistantMarkdown &&
                actual.Activities.SequenceEqual(expected.Activities) &&
                actual.WorkLog is { } work && expected.WorkLog is { } original &&
                work.ProgressMessages.SequenceEqual(original.ProgressMessages) &&
                work.FinalMarkdown == original.FinalMarkdown && work.AssistantUpdatedAt == original.AssistantUpdatedAt &&
                work.StartedAt == original.StartedAt && work.DurationMilliseconds == original.DurationMilliseconds &&
                actual.Execution?.Status == ThreadStatus.Completed && !actual.IsInherited;
        }

        (ChatTurnViewModel Turn, TurnWorkLogView Log, Button Header) Mount(
            (string Id, ChatTurnRecord Record) fixture, string answer)
        {
            vm.ActiveThread = observer.GetThread(fixture.Id)!;
            var turn = vm.ActiveTurns.Single();
            WaitFor(() => vm.ActiveThread?.ThreadId == fixture.Id &&
                timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view => ReferenceEquals(view.DataContext, turn)) &&
                timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.ChatPlainText == prompt &&
                    text.GetVisualAncestors().OfType<Control>().Any(c => ReferenceEquals(c.DataContext, turn))) &&
                Bodies().Any(body => body.SourceText == answer),
                "actual owned saved thread has mounted user and final controls");
            var log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>()
                .Single(view => ReferenceEquals(view.DataContext, turn));
            var header = log.FindControl<Button>("TurnWorkHeader")!;
            Require(turn.Record.TurnId == fixture.Record.TurnId && header is not null && Intact(fixture),
                "mounted disclosure uses the exact persisted owner");
            return (turn, log, header!);
        }

        MarkdownBody[] Bodies() => timeline.GetVisualDescendants().OfType<MarkdownBody>()
            .Where(body => body.IsEffectivelyVisible && body.Bounds.Height > 0 &&
                vm.ActiveTurns.Count == 1 && ReferenceEquals(body.Turn, vm.ActiveTurns[0]))
            .OrderBy(body => body.TranslatePoint(default, timeline)?.Y ?? double.MaxValue).ToArray();

        void CheckFold((string Id, ChatTurnRecord Record) fixture, string note, string answer)
        {
            var (turn, _, header) = Mount(fixture, answer);
            var original = Bodies().Single(body => body.SourceText == answer);
            Require(header.IsEffectivelyVisible && turn.ShowWorkHeader && !turn.ShowWorkDetails &&
                Bodies().Select(body => body.SourceText).SequenceEqual([answer]),
                "short no-tool and actual mixed work remain folded by default");
            PressHeader(header);
            Require(turn.ShowWorkDetails && Bodies().Select(body => body.SourceText).SequenceEqual([note, answer]) &&
                ReferenceEquals(original, Bodies().Single(body => body.SourceText == answer)),
                "physical fold expansion displays the original progress without replacing final");
            PressHeader(header);
            Require(!turn.ShowWorkDetails && Bodies().SequenceEqual([original]) && Intact(fixture),
                "physical fold collapse hides only progress and leaves saved source intact");
        }

        void PressHeader(Button header)
        {
            header.BringIntoView(); Pump(180);
            var point = Center(header, window);
            Require(window.InputHitTest(point) is Visual hit &&
                (ReferenceEquals(hit, header) || header.IsVisualAncestorOf(hit)),
                "physical owned work header receives pointer hit");
            Click(window, header, 320);
        }
    }
}
