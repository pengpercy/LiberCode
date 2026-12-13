using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Diagnostics;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // MessagesTimeline.logic.test.ts:251, runless=false. Codex supplies a
    // lifecycle, not a before/after token pair. Never fabricate either count.
    internal static void NativeCodexLiveCompaction(bool hoverStop = false)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "codex-compact-status";
        var root = Directory.CreateTempSubdirectory("libercode-live-compaction-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "Live status", selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            var driver = new CodexCompactionEvents();
            drivers[driver.Kind] = driver;
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Offline Codex", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
            });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm };
            var timeline = new MessagesTimeline { DataContext = vm };
            var surface = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(composer, 1);
            surface.Children.Add(timeline);
            surface.Children.Add(composer);
            var window = new Window { Content = surface, Width = 1080, Height = 820 };
            try
            {
                window.Show(); Pump(150);
                vm.ComposerText = "Ordinary offline turn.";
                Pump(70);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                var sendPoint = Center(send, window);
                if (hoverStop)
                    Require(window.InputHitTest(sendPoint) is Visual firstHit && (firstHit == send || send.IsVisualAncestorOf(firstHit)),
                        "the initial pointer targets the real Send button");
                Click(window, send);
                // Send and Stop share a seat. Only the compaction-only route leaves and re-enters it.
                if (!hoverStop) window.MouseMove(new Point(window.ClientSize.Width / 2, 80));
                WaitFor(() => vm.IsActiveThreadRunning && Thinking() == 1, "the active Codex turn reaches Thinking");
                var turn = vm.ActiveTurns.Single();
                driver.Advance();
                WaitFor(() => turn.VisibleActivities is [{ Item.Lifecycle: TurnActivityLifecycle.Running }],
                    "a real Codex notification reaches the rendered turn once, even with a duplicate start");
                Pump(240);
                Require(turn.IsLive && driver.Starts == 1 && Labels().Any(text => text is
                    "压缩上下文" or "Compact context" or "正在压缩上下文" or "Compacting context"),
                    "the real timeline shows the running compaction activity");
                Require(Compacting() == 1 && Thinking() == 0 && GenericTool() == 0,
                    $"one Codex compaction owns the live activity slot (compacting={Compacting()}, thinking={Thinking()}, generic={GenericTool()})");

                var first = turn.VisibleActivities.Single();
                driver.Advance();
                WaitFor(() => Compacted() == 1 && Thinking() == 1 && Compacting() == 0 && GenericTool() == 0,
                    "the completed activity restores Thinking without invented token counts");
                Require(ReferenceEquals(first, turn.VisibleActivities.Single()) && first.Item.Lifecycle == TurnActivityLifecycle.Completed,
                    "completion updates the same observed activity");

                driver.Advance();
                WaitFor(() => Compacting() == 1 && Labels().Contains("fixture_lookup") && Thinking() == 0,
                    "a concurrent real tool remains visible alongside a second compaction");
                driver.Advance();
                WaitFor(() => Compacted() == 2 && Compacting() == 0 && Labels().Contains("fixture_lookup") &&
                    GenericTool() == 1 && Thinking() == 0, "a still-running tool keeps its own status after compaction");
                driver.Advance();
                WaitFor(() => Compacting() == 1 && GenericTool() == 0 && Thinking() == 0 && Labels().Contains("fixture_lookup"),
                    "a third compaction can own the slot after the actual tool finishes");
                var stop = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                Point? aimed = null;
                bool OwnsPointer()
                {
                    if (!stop.IsEffectivelyVisible || !stop.IsEffectivelyEnabled || stop.CommandParameter is not ComposerStopTarget ||
                        stop.Bounds.Width <= 0 || stop.Bounds.Height <= 0) return false;
                    var point = Center(stop, window);
                    if (hoverStop) return point == sendPoint; // Do not re-aim through an open popup.
                    if (aimed != point)
                    {
                        aimed = point;
                        window.MouseMove(point);
                        return false; // Wait for hover layout before deciding whether the point is still ours.
                    }
                    return window.InputHitTest(point) is Visual hit && (hit == stop || stop.IsVisualAncestorOf(hit));
                }
                try { WaitFor(OwnsPointer, "Stop is bound to the live run and owns the pointer after hover"); }
                catch
                {
                    var hit = window.InputHitTest(Center(stop, window)) as Visual;
                    var path = hit is null ? "none" : string.Join(" > ", hit.GetVisualAncestors().Prepend(hit)
                        .Select(v => v.GetType().Name + "#" + (v as Control)?.Name + ":" + v.Bounds));
                    Console.Error.WriteLine($"Stop bounds={stop.Bounds} aimed={aimed} hit={path}");
                    throw;
                }
                var press = hoverStop ? sendPoint : Center(stop, window);
                var clicks = 0;
                if (hoverStop)
                {
                    // Do not move, dismiss, or programmatically open the tip. A real dwell
                    // must leave the original target reachable on the first press.
                    stop.Click += (_, _) => clicks++;
                    if (!ToolTip.GetIsOpen(stop)) RunTimerLoop();
                    WaitFor(() => ToolTip.GetIsOpen(stop), "the native Stop tooltip opens without leaving the Send point");
                    Pump(60);
                    var followUp = composer.FindControl<Button>("FollowUpSendButton")!;
                    var tip = stop.GetValue(ToolTipDiagnostics.ToolTipProperty) as ToolTip;
                    Require(!send.IsEffectivelyVisible && !ToolTip.GetIsOpen(send) && ToolTip.GetIsOpen(stop) &&
                        tip is { IsEffectivelyVisible: true, Content: string content } &&
                        ToolTip.GetTip(stop) is string label && label.Length != 0 && content == label &&
                        label == vm.ActiveTurnStopLabel && AutomationProperties.GetName(stop) == label &&
                        ToolTip.GetTip(followUp) is string adjacent && adjacent.Length != 0 && adjacent != label &&
                        AutomationProperties.GetName(followUp) == adjacent,
                        "Stop and the adjacent follow-up retain their own hints and accessible names");
                    Require(Center(stop, window) == press && vm.CanRequestActiveRunStop &&
                        driver.RunToken.CanBeCanceled && !driver.RunToken.IsCancellationRequested,
                        "the live stop target is stationary and the synthetic stream has not been cancelled");
                    var hovered = window.InputHitTest(press) as Visual;
                    var tipHit = tip is not null && hovered is not null && (hovered == tip || tip.IsVisualAncestorOf(hovered));
                    Require(hovered is not null && (hovered == stop || stop.IsVisualAncestorOf(hovered)),
                        $"the open hint must leave Stop clickable at the original point (tooltipHit={tipHit})");
                }
                else
                {
                    Require(aimed == press && window.InputHitTest(press) is Visual target &&
                        (target == stop || stop.IsVisualAncestorOf(target)), "Stop owns the point immediately before mouse down");
                }
                window.MouseDown(press, MouseButton.Left);
                window.MouseUp(press, MouseButton.Left);
                Pump(110);
                WaitFor(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    "the synthetic run stops without a compaction completion");
                Pump(200);
                var saved = store.GetThread(thread.ThreadId)!.Turns.Single();
                Require(saved.Execution is { Status: ThreadStatus.Interrupted, ApplicationRunId.Length: > 0 } &&
                    saved.Activities.Count(a => a.Title == "压缩上下文") == 3 && driver.Starts == 1 &&
                    Compacted() == 2 && Compacting() == 0 && Thinking() == 0 && GenericTool() == 0 &&
                    !timeline.GetVisualDescendants().OfType<Grid>().Any(g => g.Name == "LiveWorkStatusRow" && g.IsEffectivelyVisible),
                    "stop clears live status without claiming that the unfinished compaction succeeded or mutating recorded titles");

                if (hoverStop)
                {
                    using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.sqlite"));
                    Require(clicks == 1 && driver.RunToken.IsCancellationRequested &&
                        fresh.GetThread(thread.ThreadId)?.Turns is [{ Execution: { Status: ThreadStatus.Interrupted } receipt }] &&
                        receipt.ApplicationRunId == saved.Execution?.ApplicationRunId,
                        "one stationary click cancels the driver and reopens exactly one matching interrupted turn");
                }

                string[] Labels() => timeline.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsEffectivelyVisible).Select(block => block.Text ?? "").ToArray();
                int Thinking() => Labels().Count(t => t is "正在思考…" or "Thinking…");
                int GenericTool() => Labels().Count(t => t is "正在执行工具…" or "Running tools…");
                int Compacting() => Labels().Count(t => t is "正在压缩上下文" or "Compacting context");
                int Compacted() => Labels().Count(t => t is "上下文已压缩" or "Context compacted");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class CodexCompactionEvents : IStreamingProviderDriver
    {
        private readonly TaskCompletionSource[] _steps = Enumerable.Range(0, 5)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int _step;
        private int _starts;
        internal int Starts => Volatile.Read(ref _starts);
        internal CancellationToken RunToken { get; private set; }
        internal void Advance() => _steps[_step++].SetResult();
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert compaction events";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No provider probes in this fixture.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            RunToken = cancellationToken;
            Interlocked.Increment(ref _starts);
            Require(request.Command is null, "the user didn't request compaction");
            yield return new(ProviderStreamEventKind.SessionIdentity, "codex-status-session", NativeTurnId: "codex-status-turn");
            await _steps[0].Task.WaitAsync(cancellationToken);
            yield return Project("a");
            yield return Project("a");
            await _steps[1].Task.WaitAsync(cancellationToken);
            yield return Project("a", complete: true);
            await _steps[2].Task.WaitAsync(cancellationToken);
            yield return Project("lookup", tool: true);
            yield return Project("b");
            await _steps[3].Task.WaitAsync(cancellationToken);
            yield return Project("b", complete: true);
            await _steps[4].Task.WaitAsync(cancellationToken);
            yield return Project("lookup", tool: true, complete: true);
            yield return Project("c");
            await Task.Delay(Timeout.Infinite, cancellationToken);

            static ProviderStreamEvent Project(string id, bool tool = false, bool complete = false)
            {
                var item = tool ? """{"id":"lookup","type":"mcpToolCall","server":"fixture","tool":"fixture_lookup"}"""
                    : $$"""{"id":"{{id}}","type":"contextCompaction"}""";
                using var body = JsonDocument.Parse("{\"threadId\":\"codex-status-session\",\"turnId\":\"codex-status-turn\",\"item\":" + item + "}");
                var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.NonPublic | BindingFlags.Static)!;
                return (ProviderStreamEvent)project.Invoke(null, [complete ? "item/completed" : "item/started",
                    body.RootElement, new HashSet<string>(StringComparer.Ordinal)])!;
            }
        }
    }
}
