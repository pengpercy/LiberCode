using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Evidence-only candidate for frozen threadHistoryMerge.test.ts:1596.
    // Two actual independent static synthetic timelines; one genuine integer
    // mouse wheel each. Real offsets/time, no fake clock, no provider, no file
    // access, no reflection and no direct invocation of paging policy.
    internal static void NativeAdaptiveHistoryPrefetch1596()
    {
        Exercise(fast: false);
        Console.WriteLine("Native adaptive history 1596 slow control: actual slow owned wheel stayed outside measured adaptive reach; original local page retained.");
        Exercise(fast: true);
        Console.WriteLine("Native adaptive history 1596 accepted: actual fast owned wheel inside measured adaptive reach but outside static reach prepends exactly one local earlier page; previous model identities and history retained.");

        static void Exercise(bool fast)
        {
            var (workspace, total) = CreateUniformTimeline();
            workspace.Settings.StopProviderBackgroundRefresh();
            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 730, Height = 495, Content = timeline };
            try
            {
                window.Show();
                window.Activate();
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                var list = timeline.FindControl<ItemsControl>("TurnList")!;
                WaitFor(() => window.IsActive && scroll.Viewport.Height > 0 && scroll.ScrollBarMaximum.Y > 0 &&
                    list.GetRealizedContainers().Any() && workspace.ActiveTurns.Count > 0 &&
                    timeline.LiveMarkdownDisclosureVisit(workspace.ActiveTurns.Last()) is not null,
                    "actual local timeline is mounted and owns its scrolling viewport");
                Pump(450);
                var original = workspace.ActiveTurns.ToArray();
                var source = workspace.ActiveThread!;
                var initialCount = original.Length;
                Require(initialCount == TimelineHistoryPaging.InitialUserTurns && total == 550 &&
                    source.Turns.Count == total && workspace.HasEarlierHistory && !workspace.HasNewerHistory &&
                    workspace.IsStaticPreview && workspace.Providers.Count == 0 &&
                    scroll.Viewport.Height > 0 && scroll.ScrollBarMaximum.Y > 0,
                    "actual mounted latest local page and existing earlier boundary; no configured provider");

                // Arrange stage only, outside static threshold. Do not count
                // setting Offset as an input/velocity sample. Ensure the
                // actual stage has settled before measuring the real wheel.
                var distance = fast ? 500 : 100;
                var viewport = scroll.Viewport.Height;
                var maximum = scroll.ScrollBarMaximum.Y;
                var @base = Base(viewport, maximum);
                var endpoint = @base + 300;
                var stage = endpoint + distance;
                var stagedExtent = 0.0;
                var stagedViewport = 0.0;
                var stagedMaximum = 0.0;
                var stagedStart = 0.0;
                var stageVisit = timeline.LiveMarkdownDisclosureVisit(original[0]);
                Require(stageVisit is not null, "actual initial native viewport has a current exact visit");
                var stageReady = false;
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    Require(double.IsFinite(viewport) && double.IsFinite(maximum) && maximum > @base + 820 &&
                        maximum >= stage && endpoint > 0,
                        "physical fixture has enough measured scroll range to stage both frozen-style movements outside hard base");
                    var extentBefore = scroll.Extent.Height;
                    var startBefore = scroll.Offset.Y;
                    scroll.Offset = new Vector(scroll.Offset.X, stage);
                    Pump(480); // settle public arrange; outside speed window
                    stagedExtent = scroll.Extent.Height;
                    stagedViewport = scroll.Viewport.Height;
                    stagedMaximum = scroll.ScrollBarMaximum.Y;
                    stagedStart = scroll.Offset.Y;
                    var sameOwner = workspace.ActiveTurns.SequenceEqual(original) &&
                        ReferenceEquals(workspace.ActiveThread, source) &&
                        timeline.LiveMarkdownDisclosureVisit(original[0]) == stageVisit &&
                        workspace.HasEarlierHistory && !workspace.HasNewerHistory;
                    Console.WriteLine(FormattableString.Invariant($"Native adaptive history 1596 staging: fast={fast}; attempt={attempt}; before offset={startBefore:F3}/extent={extentBefore:F3}/viewport={viewport:F3}/max={maximum:F3}; requested={stage:F3}; after offset={stagedStart:F3}/extent={stagedExtent:F3}/viewport={stagedViewport:F3}/max={stagedMaximum:F3}; page={workspace.ActiveTurns.Count}; sameOwner={sameOwner}."));
                    Require(sameOwner && double.IsFinite(stagedStart) && double.IsFinite(stagedExtent) &&
                        double.IsFinite(stagedViewport) && double.IsFinite(stagedMaximum),
                        "actual stage still owns exactly the original untouched local history page");
                    Pump(100);
                    Require(Math.Abs(scroll.Offset.Y - stagedStart) <= .5 &&
                        Math.Abs(scroll.Extent.Height - stagedExtent) <= .5 &&
                        Math.Abs(scroll.Viewport.Height - stagedViewport) <= .5 &&
                        Math.Abs(scroll.ScrollBarMaximum.Y - stagedMaximum) <= .5 &&
                        workspace.ActiveTurns.SequenceEqual(original) && ReferenceEquals(workspace.ActiveThread, source) &&
                        timeline.LiveMarkdownDisclosureVisit(original[0]) == stageVisit,
                        "public arrange and passive layout are quiet before physical input or one corrected stage");
                    stageReady = Math.Abs(stagedStart - stage) <= 3 && Math.Abs(stagedViewport - viewport) <= .5 &&
                        Math.Abs(stagedMaximum - maximum) <= .5 && stagedStart > @base + 100;
                    if (stageReady) break;
                    // One allowed pre-input correction, only after verified
                    // same-owner settled native layout. No motion sample,
                    // no page load and no relaxation of wheel geometry/time.
                    viewport = stagedViewport;
                    maximum = stagedMaximum;
                    @base = Base(viewport, maximum);
                    endpoint = @base + 300;
                    stage = endpoint + distance;
                }
                Require(stageReady,
                    "actual viewport stage settled at intended offset, outside static prefetch, with unchanged local page");
                endpoint = stagedStart - distance;

                Point? wheelPoint = null;
                foreach (var y in new[] { .40, .55, .65 })
                foreach (var x in new[] { .35, .50, .65 })
                {
                    if (scroll.TranslatePoint(new Point(scroll.Bounds.Width * x, scroll.Bounds.Height * y), window) is not { } point ||
                        !HitsViewport(point)) continue;
                    wheelPoint = point;
                    break;
                }
                var pointToUse = wheelPoint ?? throw new InvalidOperationException("actual timeline has no plain viewport wheel point");
                window.MouseMove(pointToUse);
                Require(HitsViewport(pointToUse) && window.IsActive &&
                    !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled),
                    "actual unclipped wheel route hits owned viewport without nested scrolling or light-dismiss overlay");

                var changed = new List<(double Offset, double Extent, double Viewport, long Stamp)>();
                var invalid = false;
                var originStamp = Stopwatch.GetTimestamp();
                (double Offset, long Stamp)? actualEndpoint = null;
                var visit = timeline.LiveMarkdownDisclosureVisit(original[0]);
                Require(visit is not null, "actual mounted original model owns current scrolling visit");

                // Collect actual first measured offset event at the endpoint
                // before queued earlier-page projection can change the extent.
                // A later anchor correction or changed owner must not inflate
                // this wheel's measured movement or speed.
                void Observe(object? sender, AvaloniaPropertyChangedEventArgs args)
                {
                    if (args.Property != ScrollViewer.OffsetProperty && args.Property != ScrollViewer.ExtentProperty &&
                        args.Property != ScrollViewer.ViewportProperty) return;
                    if (actualEndpoint is not null || workspace.ActiveTurns.Count != initialCount) return;
                    if (!ReferenceEquals(workspace.ActiveThread, source) || !ReferenceEquals(workspace.ActiveTurns[0], original[0]) ||
                        timeline.LiveMarkdownDisclosureVisit(original[0]) != visit || changed.Count >= 240)
                    { invalid = true; return; }
                    var item = (Offset: scroll.Offset.Y, Extent: scroll.Extent.Height,
                        Viewport: scroll.Viewport.Height, Stamp: Stopwatch.GetTimestamp());
                    if (!double.IsFinite(item.Offset) || !double.IsFinite(item.Extent) || !double.IsFinite(item.Viewport) ||
                        Math.Abs(item.Extent - stagedExtent) > .5 || Math.Abs(item.Viewport - stagedViewport) > .5 ||
                        (changed.Count > 0 && item.Offset > changed[^1].Offset + .5)) invalid = true;
                    changed.Add(item);
                    if (Math.Abs(item.Offset - endpoint) <= .01)
                        actualEndpoint = (item.Offset, item.Stamp);
                }
                scroll.PropertyChanged += Observe;
                try
                {
                    // Reset immediately before real native pointer input.
                    originStamp = Stopwatch.GetTimestamp();
                    window.MouseWheel(pointToUse, new Vector(0, fast ? 10 : 2), default);
                    Pump(540);
                }
                finally { scroll.PropertyChanged -= Observe; }
                Console.WriteLine(FormattableString.Invariant($"Native adaptive history 1596 observed: fast={fast}; endpoint={actualEndpoint?.Offset}; expected={endpoint:F3}; invalid={invalid}; page={workspace.ActiveTurns.Count}; samples={string.Join("|", changed.Select(item => $"{item.Offset:F3}/{item.Extent:F3}/{item.Viewport:F3}"))}."));
                Require(actualEndpoint is not null && changed.Count >= 2 && !invalid,
                    "physical wheel reached intended actual measured endpoint with stable content/viewport and original page; no anchor motion is measured");
                var measured = actualEndpoint!.Value;
                var millis = Stopwatch.GetElapsedTime(originStamp, measured.Stamp).TotalMilliseconds;
                var displacement = stagedStart - measured.Offset;
                var speed = Math.Min(8000, displacement * 1000 / Math.Max(8, millis)) * .4;
                var reach = Math.Min(Math.Max(2400, stagedViewport * 3), @base + speed * .6);
                Console.WriteLine(FormattableString.Invariant($"Native adaptive history 1596 motion: fast={fast}; viewport={stagedViewport:F3}; maximum={stagedMaximum:F3}; start={stagedStart:F3}; end={measured.Offset:F3}; observedMs={millis:F3}; speed={speed:F3}; base={@base:F3}; reach={reach:F3}; samples={changed.Count}; page={workspace.ActiveTurns.Count}."));
                Require(double.IsFinite(millis) && millis is >= 8 and <= 400 &&
                    Math.Abs(displacement - distance) <= 3 && Math.Abs(measured.Offset - endpoint) <= .01 &&
                    measured.Offset > @base + 100 &&
                    (fast ? measured.Offset + 40 <= reach : measured.Offset >= reach + 40),
                    "actual measured slow/fast timing and distance genuinely separate adaptive and stationary lookahead; no fabricated motion witness");
                Require(ReferenceEquals(workspace.ActiveThread, source) && source.Turns.Count == 550 &&
                    workspace.HasEarlierHistory && !workspace.HasNewerHistory,
                    "actual movement retains original static source and earlier-only boundary");

                if (!fast)
                {
                    Require(workspace.ActiveTurns.SequenceEqual(original),
                        "actual slow physical wheel outside measured adaptive lookahead retains exact original page");
                    return;
                }

                if (workspace.ActiveTurns.SequenceEqual(original))
                    Console.WriteLine("Native adaptive history 1596 old outcome: actual fast wheel within adaptive lookahead but beyond static base retained the original page.");
                Require(workspace.ActiveTurns.Count == initialCount + TimelineHistoryPaging.EarlierUserTurns &&
                    original.SequenceEqual(workspace.ActiveTurns.Skip(TimelineHistoryPaging.EarlierUserTurns)),
                    "Native adaptive history 1596 regression: actual owned fast wheel within expanded reach must prepend exactly one earlier local page");
                Require(scroll.Offset.Y > 0 && list.GetRealizedContainers().Any() && source.Turns.Count == total,
                    "prefetch preserves an actual visible position above top and the entire source history");
                Pump(250);
                Require(workspace.ActiveTurns.Count == initialCount + TimelineHistoryPaging.EarlierUserTurns &&
                    original.SequenceEqual(workspace.ActiveTurns.Skip(TimelineHistoryPaging.EarlierUserTurns)),
                    "no automatic chained page from the resulting passive anchor/layout");

                bool HitsViewport(Point point) => window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, scroll) || scroll.IsVisualAncestorOf(hit)) &&
                    !hit.GetSelfAndVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, scroll))
                        .Any(ancestor => ancestor is ScrollViewer or ScrollBar);
            }
            finally { window.Close(); workspace.CloseOrchestration(); }
        }

        static (MainWindowViewModel Workspace, int Count) CreateUniformTimeline()
        {
            // All records have exactly the same simple native content shape.
            // No special final turn, worklog, provider, anchor-height shim,
            // real checkout or manually fixed row size. Still use the actual
            // normal virtualized timeline and genuine local paging.
            const int count = 550;
            var seed = new InMemoryOrchestrationEngine();
            var owner = seed.CreateThread("adaptive-history-1596", "Offline fixture", "Uniform synthetic history", Selection);
            const string reply = "This is a deterministic local conversation. No provider calls. No project files read.\n\nThe next paragraph is passive recorded content, rendered by the ordinary native transcript.\n\nA third paragraph keeps the ordinary reading surface populated.\n\nThe history source remains immutable throughout the wheel measurement.";
            var records = Enumerable.Range(0, count).Select(i => new ChatTurnRecord(
                $"adaptive-1596-turn-{i:D4}", "Inspect synthetic history item.", reply,
                "Codex", "Offline", "", Time, [], [], Execution: new(Selection, null, null))).ToArray();
            var thread = owner with { Turns = records };
            var source = new InMemoryOrchestrationEngine([thread]);
            return (new MainWindowViewModel(source, staticPreview: true) { ActiveThread = thread }, count);
        }

        static double Base(double viewport, double maximum) =>
            Math.Min(Math.Max(700, viewport * 1.25), maximum * .65);
    }
}
