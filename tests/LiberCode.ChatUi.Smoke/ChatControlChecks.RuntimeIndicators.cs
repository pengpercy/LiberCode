using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
        NativeInterruptedWorkFold();
    }

    private static void NativeInterruptedWorkFold()
    {
        // Frozen MessagesTimeline.logic.test.ts:1931, plus a not-yet-started queued successor.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-interrupted-work-fold";
        const string stoppedReply = "The interrupted partial reply remains visible.";
        const string nextReply = "Only the successor authored this reply.";
        const string commandOne = "old-work-one";
        const string commandTwo = "old-work-two";
        using var fixture = new TempInspectorFindDirectory();
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "interrupted-fold.sqlite"));
        store.WriteSettings([("project.location:" + project, fixture.Root.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var model = new ModelSelection("codex-fixture", ProviderDriverKind.Codex, "fixture", "");
        var thread = store.CreateThread(project, "Offline", "Interrupted work", model);
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var stamp = time.ToString("O");
        var before = store.AppendTurn(thread.ThreadId, "Stopped prompt", stoppedReply, model, activities:
            [new(commandOne, ActivityKind.Command, "Read first fixture", "", time.AddSeconds(2).ToString("O"), Lifecycle: TurnActivityLifecycle.Completed),
             new(commandTwo, ActivityKind.Command, "Read second fixture", "", time.AddSeconds(4).ToString("O"), Lifecycle: TurnActivityLifecycle.Completed)],
            execution: new(model, null, null, Status: ThreadStatus.Interrupted, Started: true,
                ApplicationRunId: Guid.NewGuid().ToString("N"), UserMessageAt: time, ProviderCompletedAt: time.AddSeconds(5))
                { CodexUserStoppedNativeTurnId = Guid.NewGuid().ToString("N") },
            workLog: new(stamp, 4000, [], stoppedReply, ActivityDurationMilliseconds: 4000));
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var stopped = vm.ActiveTurns.Single(turn => turn.Record.TurnId == before.TurnId);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Content = timeline, Width = 1060, Height = 920 };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => Header() is null && WorkVisible() && VisibleReply(stopped, stoppedReply) && InterruptionVisible(),
                "the exact persisted started-and-interrupted turn displays its expanded work, partial reply and stop result");
            var queuedAt = time.AddSeconds(10);
            var queued = store.AppendTurn(thread.ThreadId, "Successor prompt", "", model,
                execution: new(model, null, null, Status: ThreadStatus.Starting, Started: false,
                    ComposerQueueId: Guid.NewGuid(), ApplicationRunId: Guid.NewGuid().ToString("N"), UserMessageAt: queuedAt));
            var successor = new ChatTurnViewModel(queued) { IsLive = true };
            vm.ActiveTurns.Add(successor);
            WaitFor(() => WorkLog(successor) is not null && Header() is null && WorkVisible() &&
                successor.Record.Execution is { Started: false, ComposerQueueId: not null },
                "the later queued-but-unstarted turn actually mounts without folding the prior interrupted work");

            var started = queued.Execution! with { Started = true, Status = ThreadStatus.Running };
            typeof(ChatTurnViewModel).GetMethod("SetExecution", hidden)!.Invoke(successor, [started]);
            WaitFor(() => Header() is not null && !WorkVisible() && VisibleReply(stopped, stoppedReply),
                "native interrupted work fold red: a later real started execution folds only the earlier interrupted work");
            var foldedName = AutomationProperties.GetName(Header()!);
            Require(foldedName is not null && foldedName.Contains('4') &&
                (foldedName.Contains("You stopped after", StringComparison.Ordinal) || foldedName.Contains("停止了运行", StringComparison.Ordinal)),
                "the collapsed native header reports the measured four-second user stop, not an ordinary completed work label");
            var completed = queued with
            {
                AssistantMarkdown = nextReply,
                Execution = started with { Status = ThreadStatus.Completed, ProviderCompletedAt = time.AddSeconds(14) },
                WorkLog = new(queuedAt.ToString("O"), 4000, [], nextReply),
            };
            typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!.Invoke(successor, [completed]);
            WaitFor(() => VisibleReply(successor, nextReply) && VisibleReply(stopped, stoppedReply) && Header() is not null && !WorkVisible(),
                "the successor settles its own separate visible reply without unfolding the prior work or losing its partial reply");

            Header()!.BringIntoView();
            Button? header = null;
            WaitFor(() => (header = Header()) is { Bounds: { Width: > 0, Height: > 0 } } &&
                header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window) is { } point &&
                window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, header) || header.IsVisualAncestorOf(hit)),
                "the interrupted turn's new fold header is a real visible and hittable pointer target");
            Click(window, header!);
            WaitFor(() => WorkVisible() && VisibleReply(stopped, stoppedReply) && VisibleReply(successor, nextReply),
                "real pointer reopen restores the exact stopped activity group while both replies stay separate");
            Require(stopped.Record.Activities.Select(activity => activity.Id).SequenceEqual([commandOne, commandTwo]) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && ReferenceEquals(vm.ActiveTurns[0], stopped) &&
                ReferenceEquals(vm.ActiveTurns[1], successor), "the disclosure never replaces the active owner, work data or either actual turn");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }

        TurnWorkLogView? WorkLog(ChatTurnViewModel turn) => timeline.GetVisualDescendants().OfType<TurnWorkLogView>().SingleOrDefault(view =>
            view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, turn));
        Button? Header() => WorkLog(stopped)?.FindControl<Button>("TurnWorkHeader") is { IsEffectivelyVisible: true } button ? button : null;
        bool WorkVisible() => WorkLog(stopped)?.GetVisualDescendants().OfType<Button>().Any(button =>
            button.IsEffectivelyVisible && button.Bounds is { Width: > 0, Height: > 0 } && button.Classes.Contains("workGroupHeader") &&
            button.DataContext is TurnActivityGroupViewModel group &&
            group.Entries.Select(entry => entry.Item.Id).SequenceEqual([commandOne, commandTwo])) == true;
        bool InterruptionVisible() => timeline.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.IsEffectivelyVisible && text.Name == "RunInterruptedLabel");
        bool VisibleReply(ChatTurnViewModel turn, string source) => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
            body.IsEffectivelyVisible && ReferenceEquals(body.Turn, turn) && body.SourceText == source);
    }
}
