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
    // FINAL-only compatibility guard. The existing static-range wheel route
    // must still prepend one actual earlier page and keep its visible owner.
    // Passive layout and a later genuine downward pointer wheel cannot borrow
    // an earlier direction or chain another page. No provider/files/clock seam.
    internal static void NativeAdaptiveHistoryPrefetch1596Guards()
    {
        const int count = 550;
        var seed = new InMemoryOrchestrationEngine();
        var owner = seed.CreateThread("adaptive-history-1596-guard", "Offline fixture", "Uniform synthetic guard history", Selection);
        const string reply = "This is a deterministic local conversation. No provider calls. No project files read.\n\nThe next paragraph is passive recorded content, rendered by the ordinary native transcript.\n\nA third paragraph keeps the ordinary reading surface populated.\n\nThe history source remains immutable throughout the wheel measurement.";
        var records = Enumerable.Range(0, count).Select(i => new ChatTurnRecord(
            $"adaptive-1596-guard-{i:D4}", "Inspect synthetic history item.", reply,
            "Codex", "Offline", "", Time, [], [], Execution: new(Selection, null, null))).ToArray();
        var source = owner with { Turns = records };
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine([source]), staticPreview: true)
            { ActiveThread = source };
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
                workspace.ActiveTurns.Count > 0 && timeline.LiveMarkdownDisclosureVisit(workspace.ActiveTurns.Last()) is not null &&
                list.GetRealizedContainers().Any(), "actual guard timeline is mounted and owns its current reading surface");
            Pump(450);
            var original = workspace.ActiveTurns.ToArray();
            var actualOwner = workspace.ActiveThread!;
            var visit = timeline.LiveMarkdownDisclosureVisit(original[0]);
            Require(original.Length == TimelineHistoryPaging.InitialUserTurns && visit is not null &&
                workspace.HasEarlierHistory && !workspace.HasNewerHistory && workspace.IsStaticPreview &&
                workspace.Providers.Count == 0 && actualOwner.Turns.Count == count,
                "ordinary static local tail guard has exact original source and earlier page");

            // Set up a normal public reading offset just outside stationary
            // reach. One corrected stage is allowed only after the first has
            // settled, owns the same unchanged page, and no wheel was sent.
            var staged = false;
            var start = 0.0;
            var endpoint = 0.0;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var maximum = scroll.ScrollBarMaximum.Y;
                var viewport = scroll.Viewport.Height;
                var reach = Base();
                var wanted = reach + 100;
                Require(maximum > reach + 250 && viewport > 0 && wanted > 200,
                    "guard timeline has real room outside stationary prefetch boundary");
                scroll.Offset = new Vector(scroll.Offset.X, wanted);
                Pump(480);
                start = scroll.Offset.Y;
                var extent = scroll.Extent.Height;
                var measuredViewport = scroll.Viewport.Height;
                var measuredMaximum = scroll.ScrollBarMaximum.Y;
                endpoint = start - 200;
                Console.WriteLine(FormattableString.Invariant($"Native adaptive history 1596 guard stage: attempt={attempt}; requested={wanted:F3}; start={start:F3}; initialMax={maximum:F3}; measuredMax={measuredMaximum:F3}; page={workspace.ActiveTurns.Count}."));
                Require(OriginalPage(), "actual public arrangement cannot load or change initial guard page");
                Pump(100);
                Require(OriginalPage() && Math.Abs(scroll.Offset.Y - start) <= .5 &&
                    Math.Abs(scroll.Extent.Height - extent) <= .5 && Math.Abs(scroll.Viewport.Height - measuredViewport) <= .5,
                    "stationary guard voluntary arrangement is stable while retaining exact original page");
                staged = Math.Abs(start - wanted) <= 3 && Math.Abs(viewport - measuredViewport) <= .5 &&
                    Math.Abs(maximum - measuredMaximum) <= .5 && start > Base() && endpoint > 0 && endpoint < Base() - 50;
                if (staged) break;
            }
            Require(staged, "actual static-base wheel starts outside and will cross stationary reach before the top wall");

            (ChatTurnViewModel Turn, double Y, double Offset)? anchor = null;
            var measuredEndpoint = false;
            // Sample the actual native row position before Loaded-priority
            // prefetch projection. No fake anchor or internal method call.
            void Capture()
            {
                if (!OriginalPage() || Math.Abs(scroll.Offset.Y - endpoint) > .05 ||
                    scroll.Offset.Y <= 0 || scroll.Offset.Y > Base()) return;
                measuredEndpoint = true;
                if (FirstVisible() is { } visible)
                    anchor = (visible.Turn, visible.Y, scroll.Offset.Y);
            }
            void OffsetChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
            { if (args.Property == ScrollViewer.OffsetProperty) Capture(); }
            void LayoutScrolled(object? sender, ScrollChangedEventArgs args) => Capture();
            scroll.PropertyChanged += OffsetChanged;
            scroll.ScrollChanged += LayoutScrolled;
            try { Wheel(4); Pump(540); }
            finally { scroll.PropertyChanged -= OffsetChanged; scroll.ScrollChanged -= LayoutScrolled; }
            Require(measuredEndpoint && anchor is not null && ReferenceEquals(workspace.ActiveThread, actualOwner),
                "actual existing upward wheel reached stationary boundary with observed visible original row before prepend");
            Require(workspace.ActiveTurns.Count == original.Length + TimelineHistoryPaging.EarlierUserTurns &&
                original.SequenceEqual(workspace.ActiveTurns.Skip(TimelineHistoryPaging.EarlierUserTurns)),
                "existing stationary-range pointer wheel prepends exactly one prior native page with original model identities");
            var previousAnchor = anchor!.Value;
            WaitFor(() => list.ContainerFromIndex(workspace.ActiveTurns.IndexOf(previousAnchor.Turn)) is { } row &&
                row.TranslatePoint(default, scroll) is { } position && Math.Abs(position.Y - previousAnchor.Y) <= 6,
                "existing earlier-page prepend preserves exact original visible native row position");
            var afterPage = workspace.ActiveTurns.ToArray();
            Console.WriteLine(FormattableString.Invariant($"Native adaptive history 1596 guard anchor: old offset={previousAnchor.Offset:F3}; source={previousAnchor.Turn.Record.TurnId}; oldY={previousAnchor.Y:F3}; afterY={list.ContainerFromIndex(workspace.ActiveTurns.IndexOf(previousAnchor.Turn))?.TranslatePoint(default, scroll)?.Y:F3}; page={afterPage.Length}."));
            Pump(250);
            Require(workspace.ActiveTurns.SequenceEqual(afterPage) && scroll.Offset.Y > 0,
                "passive prepend/anchor layout cannot chain extra pages");

            // A genuine opposite physical wheel, after the prior page settles,
            // is a normal downward movement, never a prior adaptive request.
            var beforeDown = scroll.Offset.Y;
            Require(scroll.ScrollBarMaximum.Y - beforeDown > 80,
                "actual retained viewport can move downward without clamping");
            Wheel(-1);
            WaitFor(() => scroll.Offset.Y > beforeDown + 10,
                "genuine opposite wheel moves native reading surface downward");
            Pump(350);
            Require(workspace.ActiveTurns.SequenceEqual(afterPage) && ReferenceEquals(workspace.ActiveThread, actualOwner) &&
                actualOwner.Turns.Count == count && workspace.HasEarlierHistory && !workspace.HasNewerHistory,
                "downward motion does not borrow earlier adaptive intent or append/prepend another page");
            window.Width = 742;
            Pump(350);
            Require(workspace.ActiveTurns.SequenceEqual(afterPage) && ReferenceEquals(workspace.ActiveThread, actualOwner) &&
                actualOwner.Turns.Count == count,
                "passive viewport width remeasure cannot replay old wheel evidence");
            Console.WriteLine("Native adaptive history 1596 guards accepted: existing stationary upward wheel prepends one page with exact visible anchor, passive layout and genuine downward wheel keep the same page and source.");

            bool OriginalPage() => ReferenceEquals(workspace.ActiveThread, actualOwner) &&
                timeline.LiveMarkdownDisclosureVisit(original[0]) == visit && workspace.HasEarlierHistory &&
                !workspace.HasNewerHistory && workspace.ActiveTurns.SequenceEqual(original);
            double Base() => Math.Min(Math.Max(700, 1.25 * scroll.Viewport.Height), .65 * scroll.ScrollBarMaximum.Y);
            (ChatTurnViewModel Turn, double Y)? FirstVisible()
            {
                var best = int.MaxValue;
                var y = 0.0;
                foreach (var row in list.GetRealizedContainers())
                {
                    var index = list.IndexFromContainer(row);
                    if (index < 0 || index >= workspace.ActiveTurns.Count || index >= best ||
                        row.TranslatePoint(default, scroll) is not { } point || row.Bounds.Height <= 0 ||
                        point.Y + row.Bounds.Height <= 0 || point.Y >= scroll.Viewport.Height) continue;
                    best = index;
                    y = point.Y;
                }
                return best == int.MaxValue ? null : (workspace.ActiveTurns[best], y);
            }
            void Wheel(int ticks)
            {
                Point? candidate = null;
                foreach (var y in new[] { .4, .55, .65 })
                foreach (var x in new[] { .35, .5, .65 })
                    if (scroll.TranslatePoint(new Point(scroll.Bounds.Width * x, scroll.Bounds.Height * y), window) is { } p && Hits(p))
                    { candidate = p; break; }
                var point = candidate ?? throw new InvalidOperationException("actual guard has no owned plain viewport wheel point");
                window.MouseMove(point);
                Require(Hits(point) && window.IsActive && !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled),
                    "real guard wheel belongs to same scrolling viewport and no competing overlay");
                window.MouseWheel(point, new Vector(0, ticks), default);
            }
            bool Hits(Point p) => window.InputHitTest(p) is Visual hit &&
                (ReferenceEquals(hit, scroll) || scroll.IsVisualAncestorOf(hit)) &&
                !hit.GetSelfAndVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, scroll))
                    .Any(ancestor => ancestor is ScrollViewer or ScrollBar);
        }
        finally { window.Close(); workspace.CloseOrchestration(); }
    }
}
