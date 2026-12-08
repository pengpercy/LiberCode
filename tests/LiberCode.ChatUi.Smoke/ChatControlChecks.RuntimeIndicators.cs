using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void RuntimeIndicators()
    {
        var temporary = Directory.CreateTempSubdirectory("lc-runtime-dividers-");
        Window? window = null;
        try
        {
            var stamp = DateTimeOffset.UtcNow;
            var native = new ModelSelection("agy", ProviderDriverKind.Antigravity, "gemini-neon", "");
            var target = new ModelSelection("codex-custom", ProviderDriverKind.Codex, "fixture-sol", "");
            var path = Path.Combine(temporary.FullName, "test.db");
            string id;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                id = store.CreateThread("fixture", "Fixture", "Status indicators", native).ThreadId;
                store.AppendTurn(id, "First submission", "", native, execution: new(native, null, null,
                    Status: ThreadStatus.Interrupted, Started: false));
                store.AppendTurn(id, "Second submission", "Completed handoff", target, execution: new(target, native,
                    "full_thread_summary", ProviderCompletedAt: stamp, ContextTransferAttached: true));
                store.AppendTurn(id, "Third submission", "Partial reply kept", target, execution: new(target, null, null,
                    Status: ThreadStatus.Interrupted, Started: true));
                store.SwitchModel(id, target);
            }
            using var reopened = new SqliteOrchestrationEngine(path);
            var vm = new MainWindowViewModel(reopened, staticPreview: true);
            ProviderInstanceInfo[] providers =
            [
                new("agy", ProviderDriverKind.Antigravity, "Antigravity", "", true, true,
                    [new("gemini-neon", "Gemini 4 Neon", ProviderDriverKind.Antigravity, [], "", ShortName: "4 Neon")]),
                new("codex-custom", ProviderDriverKind.Codex, "geekyum", "", true, true,
                    [new("fixture-sol", "GPT 6.2 Sol", ProviderDriverKind.Codex, [], "", ShortName: "6.2 Sol")])
            ];
            vm.ActiveThread = null;
            var cache = (Dictionary<string, ChatTurnViewModel>)typeof(MainWindowViewModel)
                .GetField("_turnModels", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            cache.Clear();
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, providers);
            vm.ActiveThread = reopened.GetThread(id);
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 1080, Height = 870, Content = timeline };
            window.Show();
            Pump(320);
            var labels = timeline.GetVisualDescendants().OfType<TextBlock>().Where(x =>
                x.Name == "RunInterruptedLabel" && x.IsEffectivelyVisible).ToArray();
            var reason = timeline.GetVisualDescendants().OfType<TextBlock>().Single(x =>
                x.Name == "RunInterruptedReason" && x.IsEffectivelyVisible);
            var handoff = timeline.GetVisualDescendants().OfType<ContentControl>().Single(x =>
                x.Name == "CommittedHandoffDivider" && x.IsEffectivelyVisible);
            var source = handoff.GetVisualDescendants().OfType<TextBlock>().Single(x =>
                x.Text == "4 Neon" && x.IsEffectivelyVisible);
            var destination = handoff.GetVisualDescendants().OfType<TextBlock>().Single(x =>
                x.Text == "6.2 Sol · geekyum" && x.IsEffectivelyVisible);
            Require(labels.Length == 2 && labels.All(x => x.Text is "运行已中断" or "Run interrupted"),
                "one distinct interruption divider per interrupted turn");
            Require(reason.Text == "· Run interrupted before provider start",
                "only the pre-start interruption has the pre-start reason");
            Require(labels[0].TranslatePoint(default, timeline)!.Value.Y < source.TranslatePoint(default, timeline)!.Value.Y &&
                source.TranslatePoint(default, timeline)!.Value.X < destination.TranslatePoint(default, timeline)!.Value.X,
                "first run's interruption appears before the following handoff, whose provider endpoints are in order");
            Require(source.Foreground is ISolidColorBrush tint && tint.Color == Color.Parse("#5B87BF"),
                "the Antigravity model uses the T3 provider text tint");
            var partial = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(x =>
                x.SourceText == "Partial reply kept" && x.IsEffectivelyVisible);
            Require(partial.TranslatePoint(default, timeline)!.Value.Y < labels[1].TranslatePoint(default, timeline)!.Value.Y,
                "after a provider has started, preserve its partial response above the interruption divider");
            Require(timeline.GetVisualDescendants().OfType<SymbolIcon>().Count(x =>
                x.IconKey == "CircleStopIcon" && x.IsEffectivelyVisible) == 2, "T3-style stop glyph");

            var reopenedTurns = reopened.GetThread(id)!.Turns;
            var typedWithStaleNotice = reopenedTurns.Single(t => t.UserMessage == "Second submission") with
            {
                Notices = [new(TurnNoticeKind.Interrupted, "Stale synthetic notice")]
            };
            var completed = new ChatTurnViewModel(typedWithStaleNotice);
            Require(completed.RunInterruption is null && !completed.HasTimelineNotices &&
                completed.Record.AssistantMarkdown == "Completed handoff",
                "persisted typed success wins over a stale legacy interruption without discarding the reply");
            var cancelled = new ChatTurnViewModel(typedWithStaleNotice with
            {
                Execution = typedWithStaleNotice.Execution! with { Status = ThreadStatus.Cancelled, Started = false, ProviderCompletedAt = null }
            });
            Require(cancelled.RunInterruption is null && !cancelled.HasTimelineNotices && cancelled.ShowTerminalStatus,
                "typed cancellation keeps its own status instead of showing a stale interruption");
            var legacy = new ChatTurnViewModel(typedWithStaleNotice with { Execution = null });
            Require(legacy.RunInterruption?.Detail == "Stale synthetic notice" && !legacy.HasTimelineNotices,
                "old imports without typed execution still show exactly one interruption");
            completed.IsLive = true;
            Require(completed.RunInterruption is null && !completed.HasTimelineNotices,
                "an unfinished turn does not display a legacy stop result");
            typeof(ChatTurnViewModel).GetMethod("MarkLocalSaveFailed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(legacy, null);
            Require(legacy.RunInterruption is null && !legacy.HasTimelineNotices && legacy.ShowTerminalStatus,
                "a local settlement error supersedes a legacy stop display");

            var running = new ChatTurnViewModel(new("live-single", "Run", "", "Codex", "Fixture", "", stamp.ToString("O"), [], [],
                Execution: new(target, null, null, Status: ThreadStatus.Running))) { IsLive = true };
            var method = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var command = "/bin/zsh -lc 'rtk git status\nrtk git diff'";
            method.Invoke(running, [new TurnActivityItem[] { new("cmd", ActivityKind.Command, command, "", stamp.ToString("O"),
                Lifecycle: TurnActivityLifecycle.Running) }]);
            var log = new TurnWorkLogView { DataContext = running };
            window.Content = log;
            Pump(240);
            Require(log.GetVisualDescendants().OfType<TextBlock>().Any(x =>
                x.Name == "RunningActivityProgram" && x.IsEffectivelyVisible && x.Text == "rtk"),
                "standalone live tool row shows the executable without its arguments");
            var live = running.VisibleActivities.Single();
            Require(live.Item.Title == command && live.HasCommandText, "original multiline command remains available on expand");
        }
        finally
        {
            window?.Close();
            temporary.Delete(true);
        }
        Console.WriteLine("Runtime indicators: persisted interruption, ordered account handoff, and compact running command");
    }
}
