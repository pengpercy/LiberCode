using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // MessagesTimeline.logic.test.ts:1435. No driver, watcher, filesystem or send:
    // replay typed notifications into a disposable native timeline.
    internal static void NativeWatchSignoff()
    {
        const string summary = "Closed #25391, #24213, and #16016 as fixed, plus #16252 since it no longer occurs, each with a reason comment; #25623 was already closed, and #25632 is now updated with main merged in at 0a511f7.";
        const string final = "Watching #25632.";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
        var trackerType = typeof(CodexCliDriver).Assembly.GetType("LiberCode.Providers.CodexWatchReplyTracker");
        foreach (var scenario in new[] { "watch", "streamed", "other-provider", "other-server", "productive", "unfinished", "failed", "commentary", "other-turn", "unknown-phase" })
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Recorded turn", Selection);
            var vm = CreateT3UiWorkspace(engine, thread);
            var turn = new ChatTurnViewModel(new("turn", "Ship the PR", "", "Codex", "Fixture", "", Time,
                [], [], Execution: new(Selection, null, null, Status: ThreadStatus.Running))) { IsLive = true };
            vm.ActiveTurns.Add(turn);
            var projection = new ToolActivityProjection();
            var activities = new List<TurnActivityItem>();
            var streamed = new HashSet<string>();
            // On the old tree the optional presentation evidence is absent. The
            // same adapter still produces the complete stored work and messages.
            var tracker = trackerType is null ? null : Activator.CreateInstance(trackerType, nonPublic: true);
            const string work = """{"id":"before","type":"commandExecution","command":"recorded","status":"completed","exitCode":0}""";
            Replay("item/completed", work);
            var phase = scenario switch { "commentary" => "commentary", "unknown-phase" => "unknown", _ => "partial_answer" };
            if (scenario == "streamed") Replay("item/agentMessage/delta", summary, deltaId: "reply");
            Replay("item/completed", $$"""{"type":"agentMessage","id":"reply","text":"{{summary}}","phase":"{{phase}}"}""");
            var server = scenario == "other-server" ? "different" : "t3-code";
            var nativeTurn = scenario == "other-turn" ? "different" : "one";
            var status = scenario == "failed" ? "failed" : "completed";
            Replay("item/started", $$"""{"id":"watch","type":"mcpToolCall","server":"{{server}}","tool":"watch_pull_request","status":"inProgress"}""", nativeTurn);
            if (scenario != "unfinished")
                Replay("item/completed", $$$"""{"id":"watch","type":"mcpToolCall","server":"{{{server}}}","tool":"watch_pull_request","status":"{{{status}}}","result":{"content":[]},"error":null}""", nativeTurn);
            if (scenario == "productive") Replay("item/completed", work.Replace("before", "later", StringComparison.Ordinal));
            if (scenario == "streamed") Replay("item/agentMessage/delta", final, deltaId: "signoff");
            Replay("item/completed", $$"""{"type":"agentMessage","id":"signoff","text":"{{final}}","phase":"final_answer"}""");
            var completion = trackerType?.GetMethod("Complete", hidden)!.Invoke(tracker, [null]) ??
                new ProviderStreamEvent(ProviderStreamEventKind.Completed, "");
            typeof(ChatTurnViewModel).GetMethod("ObserveWatchReply", hidden)?.Invoke(turn, [projection, completion]);
            var log = (TurnWorkLog)typeof(ChatTurnViewModel).GetMethod("FinishWorkLog", hidden)!
                .Invoke(turn, [DateTimeOffset.Now, 800L])!;
            var transcript = summary + "\n\n" + final;
            var owner = scenario == "other-provider" ? Selection with { Driver = ProviderDriverKind.Claude } : Selection;
            var saved = engine.AppendTurn(thread.ThreadId, "Ship the PR", transcript, owner, activities,
                execution: new(owner, null, null), workLog: log);
            typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!.Invoke(turn, [saved]);
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 960, Height = 780, Content = timeline };
            try
            {
                window.Show(); Pump(235);
                Require(turn.ShowWorkHeader && !turn.ShowWorkDetails && Bodies().Count(text => text == final) == 1 &&
                    log.ProgressMessages is [{ AfterActivityCount: 1, Markdown: summary }] && log.FinalMarkdown == final &&
                    activities.Count == (scenario == "productive" ? 3 : 2) &&
                    activities[1].Lifecycle == (scenario switch { "unfinished" => TurnActivityLifecycle.Running,
                        "failed" => TurnActivityLifecycle.Failed, _ => TurnActivityLifecycle.Completed }),
                    $"real adapter projection has a single watch activity and both distinct messages: {scenario}");
                var initiallyVisible = Bodies();
                ClickDisclosure();
                Require(turn.ShowWorkDetails && Bodies().SequenceEqual([summary, final]) &&
                    turn.PresentedWorkRows.OfType<TurnProgressViewModel>().Single().Message == log.ProgressMessages[0] &&
                    turn.VisibleActivities.Select(a => a.Item).SequenceEqual(activities),
                    $"opening work shows both messages once in original order, with the full activity log: {scenario}; {Evidence()}");
                ClickDisclosure();
                string[] expected = scenario is "watch" or "streamed" ? [summary, final] : [final];
                Require(!turn.ShowWorkDetails && initiallyVisible.SequenceEqual(expected) && Bodies().SequenceEqual(expected),
                    $"only a completed, same-turn T3 watch keeps the earlier reply visible before and after folding: {scenario}; {Evidence()}");
                var stored = engine.GetThread(thread.ThreadId)!.Turns.Single();
                Require(stored.AssistantMarkdown == transcript && stored.WorkLog == log && stored.Activities.SequenceEqual(activities),
                    "disclosure changes neither the transcript nor the recorded activity sequence");
            }
            finally { window.Close(); }

            void ClickDisclosure()
            {
                var header = VisibleWorkHeader(timeline);
                Require(window.InputHitTest(Center(header, window)) is Avalonia.Visual hit &&
                    (header == hit || header.IsVisualAncestorOf(hit)), $"work header hit test: {scenario}; {Evidence()}");
                Click(window, header, 320);
            }

            string Evidence() =>
                $"open={turn.ShowWorkDetails}; visible={string.Join(",", Bodies().Select(t => t == summary ? "reply" : "final"))}; " +
                $"progress={turn.PresentedWorkRows.OfType<TurnProgressViewModel>().Count()}; " +
                $"activities={turn.VisibleActivities.Select(a => a.Item).SequenceEqual(activities)}";

            string[] Bodies() => timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Where(body => body.IsEffectivelyVisible && body.SourceText is summary or final)
                .Select(body => body.SourceText!).ToArray();

            void Replay(string method, string item, string turnId = "one", string? deltaId = null)
            {
                using var doc = JsonDocument.Parse(deltaId is null
                    ? $$"""{"threadId":"local","turnId":"{{turnId}}","item":{{item}} }"""
                    : $$"""{"threadId":"local","turnId":"{{turnId}}","itemId":"{{deltaId}}","delta":"{{item}}"}""");
                trackerType?.GetMethod("Observe", hidden)!.Invoke(tracker, [method, doc.RootElement, "local", "one"]);
                if (project.Invoke(null, [method, doc.RootElement, streamed]) is not ProviderStreamEvent evt)
                {
                    Require(scenario == "streamed" && method == "item/completed", "streamed completion is not appended twice");
                    return;
                }
                if (evt.Kind == ProviderStreamEventKind.TextDelta)
                {
                    typeof(ChatTurnViewModel).GetMethod("AppendReply", hidden)!.Invoke(turn, [evt.Text, evt.StartsMessage]);
                    return;
                }
                var closed = evt.Kind == ProviderStreamEventKind.ToolCallCompleted;
                var incoming = new TurnActivityItem("local-" + evt.ActivityId, evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName),
                    evt.Text, "", Time, Lifecycle: evt.ToolFailed ? TurnActivityLifecycle.Failed : TurnActivityLifecycle.Unknown);
                if (projection.Apply(activities, incoming, evt.ActivityId, evt.ToolName, closed))
                    typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", hidden)!.Invoke(turn, [activities]);
            }
        }
    }
}
