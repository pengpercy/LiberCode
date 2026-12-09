using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static bool CaptureColdPerformanceFrame()
    {
        if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_COLD_FRAME") != "1") return false;
        var (vm, _) = CreatePerformanceTimeline();
        var window = new MainWindow { Width = 1200, Height = 800, DataContext = vm };
        var deadline = Stopwatch.StartNew();
        window.Show();
        try
        {
            while (deadline.Elapsed < TimeSpan.FromSeconds(5))
            {
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                if (frame is not null && frame.PixelSize.Width >= 100 && frame.PixelSize.Height >= 100)
                {
                    // A renderer-produced bitmap, not a window-open or frame-request marker.
                    Console.WriteLine(FormattableString.Invariant(
                        $"LC_PERF_FIRST_FRAME fixture=main-window-550-v1 backend=avalonia-headless-skia width={frame.PixelSize.Width} height={frame.PixelSize.Height} window_to_bitmap_ms={deadline.Elapsed.TotalMilliseconds:F3}"));
                    return true;
                }
                Thread.Sleep(2);
            }
            throw new InvalidOperationException("Headless MainWindow did not produce a frame within the fixture deadline.");
        }
        finally { window.Close(); }
    }

    private static void LongTimelinePerformanceBaseline()
    {
        if (Environment.GetEnvironmentVariable("LIBERCODE_PERF_BASELINE") != "1") return;
        var (vm, history) = CreatePerformanceTimeline();
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 730, Height = 495, Content = timeline };
        window.Show();
        try
        {
            Pump(250);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            var initial = vm.ActiveTurns.Count;
            Require(initial is > 0 and <= 10, "550-turn timeline initially projects only the current page");
            var pageSamples = new List<double>();
            var maxRealized = 0;
            // Use the visible production 'Load earlier' control for every page.
            for (var page = 0; page < 40 && vm.ActiveTurns.Count < history; page++)
            {
                Button? earlier = null;
                for (var wait = 0; wait < 12 && earlier is null; wait++)
                {
                    scroll.ScrollToHome();
                    list.ScrollIntoView(0);
                    Pump(55);
                    earlier = list.ContainerFromIndex(0)?.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(button => button.Name == "LoadEarlier" && button.IsEffectivelyVisible &&
                            button.TranslatePoint(default, scroll) is { Y: >= 0 } at && at.Y < scroll.Bounds.Height - button.Bounds.Height);
                }
                Require(earlier is not null, $"load-earlier control not reachable for page {page + 1} (projection {vm.ActiveTurns.Count}, offset {scroll.Offset.Y:F1})");
                var before = vm.ActiveTurns.Count;
                var start = Stopwatch.GetTimestamp();
                Click(window, earlier!, settleMs: 0);
                pageSamples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Require(vm.ActiveTurns.Count > before && vm.ActiveTurns.Count - before <= 20, "earlier history grew by one bounded page");
                Pump(100);
                ObserveRealized();
            }

            Require(vm.ActiveTurns.Count == history && vm.ActiveTurns[0].Record.TurnId == "perf-turn-0",
                "all 550 earlier turns are reachable through real paging");
            list.ScrollIntoView(history / 2);
            Pump(250);
            const int warmup = 4, samples = 20;
            var wheelSamples = new List<double>();
            var pointer = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), window)!.Value;
            for (var i = 0; i < warmup + samples; i++)
            {
                var before = scroll.Offset.Y;
                var start = Stopwatch.GetTimestamp();
                window.MouseWheel(pointer, new Vector(0, (i & 1) == 0 ? 1 : -1), default);
                while (Math.Abs(scroll.Offset.Y - before) < 2 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 750)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Thread.Sleep(2);
                }
                Require(Math.Abs(scroll.Offset.Y - before) >= 2, "real wheel input did not move the 550-turn timeline within 750 ms");
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i >= warmup) wheelSamples.Add(elapsed);
                Pump(100);
                ObserveRealized();
            }

            list.ScrollIntoView(history - 1);
            scroll.ScrollToEnd();
            Pump(200);
            var header = VisibleWorkHeader(timeline);
            var anchoredAt = header.TranslatePoint(default, scroll)!.Value.Y;
            Require(anchoredAt >= 0 && anchoredAt + header.Bounds.Height <= scroll.Bounds.Height,
                $"tail disclosure header must be inside the viewport, not just in the virtual cache (Y={anchoredAt:F1})");
            var tail = vm.ActiveTurns[^1];
            var wasExpanded = tail.ShowWorkDetails;
            Click(window, header, settleMs: 0);
            Require(tail.ShowWorkDetails != wasExpanded, "the native click actually toggles the measured tail disclosure");
            var drift = 0d;
            var missingFrames = 0;
            for (var frame = 0; frame < 24; frame++)
            {
                Pump(20);
                var y = timeline.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(x => x.Name == "TurnWorkHeader" && x.IsEffectivelyVisible)
                    ?.TranslatePoint(default, scroll)?.Y;
                if (y is { } observed) drift = Math.Max(drift, Math.Abs(observed - anchoredAt));
                else missingFrames++;
            }

            var measuredDrift = missingFrames == 24 ? "unobserved" : drift.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            Require(maxRealized is > 0 and <= 50, $"viewport realized {maxRealized} containers for {history} turns");
            Publish("timeline-load-earlier-handler", pageSamples, 0);
            Publish("timeline-wheel-to-offset", wheelSamples, warmup);
            Console.WriteLine(FormattableString.Invariant(
                $"LC_PERF_GATE fixture=timeline-550-v1 corpus_turns={history} initial_projected={initial} maximum_realized={maxRealized} realized_limit=50 anchor_drift_px={measuredDrift} anchor_limit_px=2 missing_frames={missingFrames} wheel_deadline_ms=750"));

            Require(drift <= 2 && missingFrames == 0, $"long-history work disclosure anchor drift px={measuredDrift}, with {missingFrames}/24 missing frames");

            void ObserveRealized()
            {
                var count = Enumerable.Range(0, vm.ActiveTurns.Count).Count(i => list.ContainerFromIndex(i) is { IsEffectivelyVisible: true });
                maxRealized = Math.Max(maxRealized, count);
            }

            static void Publish(string metric, List<double> values, int warm)
            {
                values.Sort();
                double At(double fraction) => values[(int)Math.Ceiling(values.Count * fraction) - 1];
                Console.WriteLine(FormattableString.Invariant(
                    $"LC_PERF metric={metric} fixture=timeline-550-v1 backend=avalonia-headless-skia samples={values.Count} warmup={warm} p50_ms={At(.50):F3} p95_ms={At(.95):F3}"));
            }
        }
        finally { window.Close(); }
    }

    private static (MainWindowViewModel Workspace, int History) CreatePerformanceTimeline()
    {
        const int count = 550;
        var engine = new InMemoryOrchestrationEngine();
        var seed = engine.CreateThread("performance-fixture", "Offline fixture", "Synthetic timeline", Selection);
        var records = Enumerable.Range(0, count).Select(i => new ChatTurnRecord(
            $"perf-turn-{i}", $"Inspect synthetic history item {i}.",
            $"Result for fixture {i}. This is a deterministic local conversation.\n\n- No real provider calls.\n- No external project files read.",
            "Codex", "Offline", "", Time, [], [],
            Execution: new(Selection, null, null), WorkLog: i < count - 1 ? null : MakeWork(20))).ToArray();
        var thread = seed with { Turns = records };
        var source = new InMemoryOrchestrationEngine([thread]);
        return (new MainWindowViewModel(source, staticPreview: true) { ActiveThread = thread }, records.Length);
    }
}
