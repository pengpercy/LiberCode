using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCollapsedLatestCompaction()
    {
        // Frozen threadFeed.test.ts:359: first compaction, one command,
        // second compaction. Same timestamp deliberately; original work
        // order, rather than elapsed time or textual title, identifies latest.
        const string firstId = "first-compaction";
        const string secondId = "second-compaction";
        const string ordinaryId = "fixture-command";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var first = new TurnActivityItem(firstId, ActivityKind.Tool, "opaque compaction fixture one", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        var ordinary = new TurnActivityItem(ordinaryId, ActivityKind.Command, "fixture command", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        var second = new TurnActivityItem(secondId, ActivityKind.Tool, "opaque compaction fixture two", "", Time,
            Lifecycle: TurnActivityLifecycle.Completed);
        TurnActivityItem[] storedItems = [first, ordinary, second];
        var fixture = Directory.CreateTempSubdirectory("libercode-latest-collapsed-compaction-");
        Window? window = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "state.db"));
            var thread = store.CreateThread("fixture-project", "Fixture", "Compaction", Selection);
            var settled = store.AppendTurn(thread.ThreadId, "Synthetic prompt", "Synthetic final answer", Selection,
                activities: storedItems, execution: new(Selection, null, null, Status: ThreadStatus.Completed),
                workLog: MakeWork(0));
            var turn = NewLive(settled);
            var log = new TurnWorkLogView { DataContext = turn };
            var host = window = new Window { Width = 860, Height = 680, Content = new StackPanel { Children = { log } } };
            host.Show(); host.Activate();
            Apply(turn, "ConfigureLiveActivity", "Fixture provider");
            Apply(turn, "ObserveLiveProviderOutput", "正在思考…");
            Apply(turn, "RegisterLiveCompaction", firstId, false);
            Apply(turn, "SetLiveActivities", (object)new[] { first with { Lifecycle = TurnActivityLifecycle.Running } });
            Apply(turn, "SetLiveActivities", (object)new[] { first, ordinary });
            Apply(turn, "RegisterLiveCompaction", secondId, false);
            Apply(turn, "SetLiveActivities", (object)new[] { first, ordinary, second with { Lifecycle = TurnActivityLifecycle.Running } });
            Apply(turn, "SetLiveActivities", (object)storedItems);
            var admitted = turn.VisibleActivities.ToArray();
            Wait(() => turn.IsLive && CompactedLabels().Count == 2 &&
                CompactedLabels().Select(label => label.DataContext).SequenceEqual(new object[] { admitted[0], admitted[2] }) &&
                turn.PresentedWorkRows.OfType<TurnActivityViewModel>().Any(row => ReferenceEquals(row, admitted[1]) &&
                    row.Item == ordinary) && OrdinaryLabelMounted(),
                "two exact live admitted compactions remain visible in original order with ordinary standalone command");
            Require(Summary() is null && Durable(), "live work has no separate collapsed completed divider and durable source unchanged");
            Apply(turn, "Complete", settled);
            Wait(() => !turn.IsLive && turn.ShowWorkHeader && !turn.ShowWorkDetails &&
                log.FindControl<Button>("TurnWorkHeader") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "actual settled mounted work header starts closed");
            Pump(320);
            Require(turn.VisibleActivities.Zip(admitted).All(pair => ReferenceEquals(pair.First, pair.Second)) && Durable(),
                "same admitted activity identities settle in place, source and stored turn unchanged");
            Console.WriteLine("Native latest compaction preflight: two exact live admitted rows with original tool order, same completed model and folded work header.");
            var summary = Summary();
            Require(summary is { IsEffectivelyVisible: true, Content: TurnActivityViewModel latest } &&
                ReferenceEquals(latest, admitted[2]) &&
                CompactedLabels().Count == 1 && ReferenceEquals(CompactedLabels().Single().DataContext, admitted[2]),
                "native latest compaction red: settled folded work must retain only the latest admitted completed compaction divider");
            Require(!turn.IsWorkDisclosureOpen && Durable(), "only the latest passive divider is visible, not earlier tool or compaction rows");

            Toggle();
            Wait(() => turn.IsWorkExpanded && Summary() is null && CompactedLabels().Count == 2 &&
                CompactedLabels().Select(label => label.DataContext).SequenceEqual(new object[] { admitted[0], admitted[2] }),
                "physical expand mounts the two original compaction rows in admitted order without an extra summary");
            var ordered = turn.PresentedWorkRows.ToArray();
            Require(ordered.Length == 3 && ReferenceEquals(ordered[0], admitted[0]) &&
                ReferenceEquals(ordered[1], admitted[1]) && admitted[1].Item == ordinary && OrdinaryLabelMounted() &&
                ReferenceEquals(ordered[2], admitted[2]),
                "ordinary work remains exactly between the two original compactions");
            Toggle();
            Wait(() => !turn.IsWorkExpanded && Summary()?.Content == admitted[2] &&
                CompactedLabels().Count == 1 && ReferenceEquals(CompactedLabels().Single().DataContext, admitted[2]),
                "physical collapse restores latest exact divider only");
            Apply(turn, "SetFindWorkRevealed", true);
            Wait(() => turn.IsWorkDisclosureOpen && !turn.IsWorkExpanded && Summary() is null &&
                CompactedLabels().Count == 2, "temporary Find reveal shows original work without altering manual fold");
            Apply(turn, "SetFindWorkRevealed", false);
            Wait(() => !turn.IsWorkDisclosureOpen && Summary()?.Content == admitted[2] && CompactedLabels().Count == 1,
                "closing temporary reveal restores latest divider without changing user expansion");
            Require(Durable(), "presentation, expansions and Find never write stored turn or queue");
            Console.WriteLine("Native latest compaction vectors: actual physical folded newest identity, expanded both in original order, collapses and temporary Find reveal restore correctly.");

            // The identical persisted record has no live admission receipt
            // after reconstruction; raw text and IDs cannot grant a summary.
            var historical = new ChatTurnViewModel(settled);
            log.DataContext = historical; Pump(320);
            Require(Summary() is null && !historical.IsWorkDisclosureOpen && historical.ShowWorkHeader &&
                historical.VisibleActivities.Count == 3, "historical titles or IDs do not fabricate a live admitted divider");

            // Reuse the real live admission method for refusal controls only;
            // no real agent, provider, shell or history mutation.
            var failed = NewLive(settled);
            AdmitBoth(failed, storedItems);
            Apply(failed, "Complete", settled with { Execution = settled.Execution! with { Status = ThreadStatus.Failed } });
            log.DataContext = failed; Pump(320);
            Require(Summary() is null && failed.VisibleActivities.Count == 3 && failed.ShowWorkDetails,
                "failed terminal work keeps existing unfolded failure presentation");
            var interrupted = NewLive(settled);
            AdmitBoth(interrupted, storedItems);
            Apply(interrupted, "Complete", settled with { Execution = settled.Execution! with { Status = ThreadStatus.Interrupted } });
            log.DataContext = interrupted; Pump(320);
            Require(Summary() is null && interrupted.VisibleActivities.Count == 3 && interrupted.ShowWorkDetails,
                "interrupted terminal work keeps original unfolded work, not a successful summary");
            var failedLatest = NewLive(settled);
            var failedItems = new[] { first, ordinary, second with { Lifecycle = TurnActivityLifecycle.Failed } };
            AdmitBoth(failedLatest, failedItems);
            Apply(failedLatest, "Complete", settled with { Activities = failedItems });
            log.DataContext = failedLatest; Pump(320);
            Require(Summary() is null && failedLatest.VisibleActivities.Count == 3,
                "most recent failed compaction cannot fall back to older success");
            var ambiguous = NewLive(settled);
            var duplicated = new[] { first, ordinary, second, second with { Title = "ambiguous duplicate" } };
            AdmitBoth(ambiguous, duplicated);
            Apply(ambiguous, "Complete", settled with { Activities = duplicated });
            log.DataContext = ambiguous; Pump(320);
            Require(Summary() is null && ambiguous.VisibleActivities.Count == 4,
                "duplicate latest admitted identity never fabricates an exact selected divider");
            Require(Durable(), "all controls leave independently reopened SQLite record, prompt, activity order, and queue untouched");
            Console.WriteLine("Native latest compaction accepted: latest admitted completed row only while folded, both expanded, live/failed/interrupted/history/ambiguous controls preserved.");

            ContentControl? Summary() => log.GetVisualDescendants().OfType<ContentControl>()
                .SingleOrDefault(item => item.Name == "CollapsedLatestCompactionRow" && item.IsEffectivelyVisible &&
                    item.Bounds is { Width: > 0, Height: > 0 });
            List<TextBlock> CompactedLabels() => log.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.Bounds.Height > 0 &&
                    label.Text is "上下文已压缩" or "Context compacted")
                .OrderBy(label => label.TranslatePoint(default, log)!.Value.Y).ToList();
            bool OrdinaryLabelMounted() => log.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => ReferenceEquals(label.DataContext, admitted[1]) && label.IsEffectivelyVisible &&
                    label.Bounds.Height > 0 && label.Text == admitted[1].RowLabel);
            void Toggle()
            {
                var header = log.FindControl<Button>("TurnWorkHeader")!;
                header.BringIntoView(); Pump(40);
                var point = Center(header, host);
                Require(host.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(header, hit) || header.IsVisualAncestorOf(hit)),
                    "actual physical work fold header owns the pointer");
                Click(host, header);
                Pump(320);
            }
            bool Durable()
            {
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "state.db"));
                var original = observer.GetThread(thread.ThreadId)!.Turns.Single();
                return original.TurnId == settled.TurnId && original.UserMessage == settled.UserMessage &&
                    original.AssistantMarkdown == settled.AssistantMarkdown && original.Activities.SequenceEqual(storedItems) &&
                    original.Execution?.Status == ThreadStatus.Completed && observer.ReadComposerQueue().Count == 0;
            }
        }
        finally
        {
            window?.Close();
            fixture.Delete(recursive: true);
        }

        static ChatTurnViewModel NewLive(ChatTurnRecord saved) =>
            new(saved with { AssistantMarkdown = "", Activities = [], Execution = saved.Execution! with { Status = ThreadStatus.Running } })
            { IsLive = true };
        static void AdmitBoth(ChatTurnViewModel model, TurnActivityItem[] items)
        {
            Apply(model, "RegisterLiveCompaction", firstId, false);
            Apply(model, "RegisterLiveCompaction", secondId, false);
            Apply(model, "SetLiveActivities", (object)items);
        }
        static void Apply(ChatTurnViewModel model, string method, params object?[] values) =>
            typeof(ChatTurnViewModel).GetMethod(method, hidden)!.Invoke(model, values);
        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
