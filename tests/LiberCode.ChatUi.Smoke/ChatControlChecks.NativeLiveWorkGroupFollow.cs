using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLiveWorkGroupFollow()
    {
        Run(detached: false, aggregate: false);
        Run(detached: true, aggregate: false);
        Run(detached: false, aggregate: true);
        Run(detached: true, aggregate: true);
        Console.WriteLine("Native live disclosure accepted: live end following preserved; detached view stays detached.");

        void Run(bool detached, bool aggregate)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("live-disclosure", "Fixture", "Live heading", Selection);
            var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
            for (var i = 0; i < 12; i++)
                vm.ActiveTurns.Add(new(new ChatTurnRecord($"past-{i}", $"Earlier context {i}", "Stored paragraph.",
                    "Fixture", "Offline", "", Time, [], [], Execution: new(Selection, null, null))));
            var live = new ChatTurnViewModel(new ChatTurnRecord("real-live-tail", "Owned live prompt", "", "Fixture",
                "Offline", "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true };
            Apply("ConfigureLiveActivity", "Fixture");
            Apply("ApplyLiveStartupPhase", "ready");
            Apply("ObserveLiveProviderOutput", "正在执行工具…");
            Apply("SetLiveActivities", (object)new[]
            {
                new TurnActivityItem("one", ActivityKind.Command, "printf fixture", "", Time, Lifecycle: TurnActivityLifecycle.Completed),
                new TurnActivityItem("two", ActivityKind.Command, "printf next-fixture", "", Time, Lifecycle: TurnActivityLifecycle.Running)
            });
            vm.ActiveTurns.Add(live);
            var timeline = new MessagesTimeline { DataContext = vm };
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var follow = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", hidden)!.GetValue(timeline)!;
            var jump = typeof(MessagesTimeline).GetField("_jumpIndex", hidden)!;
            var scrollAnimating = typeof(MessagesTimeline).GetField("_scrollAnimating", hidden)!;
            scroll.AllowAutoHide = false;
            var window = new Window { Content = timeline, Width = 930, Height = 600 };
            try
            {
                window.Show(); window.Activate(); Pump(320);
                scroll.ScrollToEnd();
                WaitFor(() => scroll.ScrollBarMaximum.Y > 300 && AtEnd() && follow.Mode == TimelineFollowMode.FollowingEnd &&
                    jump.GetValue(timeline) is null && scrollAnimating.GetValue(timeline) is false,
                    "actual native live tail and stable measured viewport");
                if (aggregate)
                {
                    var heading = WaitForAggregate(expanded: true,
                        "native live aggregate disclosure red: the exact streaming turn has a physically hittable aggregate work heading");
                    Require(GroupHeaderVisible(),
                        "the aggregate initially preserves the existing visible nested work controls");
                    Click(window, heading, 270);
                    WaitFor(() => AggregateHeader() is { IsChecked: false } && !GroupHeaderVisible() && AtEnd() && follow.Mode == TimelineFollowMode.FollowingEnd &&
                        jump.GetValue(timeline) is null && scrollAnimating.GetValue(timeline) is false,
                        "actual aggregate collapse hides the nested work while keeping the prepared viewport at bottom");
                }
                if (detached)
                {
                    var rail = scroll.GetVisualDescendants().OfType<ScrollBar>()
                        .Single(x => x.Orientation == Orientation.Vertical && x.IsEffectivelyVisible);
                    var thumb = rail.GetVisualDescendants().OfType<Thumb>()
                        .Single(x => x.IsEffectivelyVisible && x.Bounds.Height > 0);
                    var point = Center(thumb, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                    Pump(110);
                    Require(AtEnd() && follow.Mode == TimelineFollowMode.FreeScrolling,
                        "actual thumb interaction releases following while physically still at bottom");
                }
                if (aggregate)
                {
                    var heading = WaitForAggregate(expanded: false,
                        "the current collapsed live-tail aggregate has a real pointer target at the same viewport");
                    Require(AtEnd() && !GroupHeaderVisible() && ReferenceEquals(vm.ActiveTurns[^1], live),
                        "the exact mounted live-tail aggregate is collapsed before the physical click at the measured bottom");
                    Click(window, heading, 270);
                    WaitFor(() => AggregateHeader() is { IsChecked: true } && GroupHeaderVisible(),
                        "actual aggregate heading expands to reveal the same turn's nested work controls");
                }
                else
                {
                    Button? header = null;
                    WaitFor(() => (header = GroupHeader()) is not null && OwnsPointerHit(header),
                        "real collapsed group in exact live row owns a physical pointer target");
                    var group = (TurnActivityGroupViewModel)header!.DataContext!;
                    Require(AtEnd() && !group.IsExpanded && ReferenceEquals(vm.ActiveTurns[^1], live),
                        "the still-collapsed exact live tail remains at the measured bottom");
                    Click(window, header, 270);
                    WaitFor(() => group.IsExpanded, "physical heading expands its owned group");
                }
                var initialMax = scroll.ScrollBarMaximum.Y;
                const string sentinel = "Streamed reply sentinel";
                Apply("AppendReply", string.Concat(Enumerable.Repeat("Streamed reply.\n\n", 40)) + sentinel, false);
                WaitFor(() => live.StreamingText.Contains(sentinel, StringComparison.Ordinal) &&
                    scroll.ScrollBarMaximum.Y > initialMax + 150, "same live row streams and creates a newly measured lower tail");
                Pump(450);
                if (detached)
                    Require(follow.Mode == TimelineFollowMode.FreeScrolling &&
                        scroll.ScrollBarMaximum.Y - scroll.Offset.Y > scroll.Viewport.Height / 3,
                        "detached navigation is not rearmed by disclosure or streamed reply");
                else
                {
                    Console.WriteLine("Native live disclosure preflight: expanded actual owned work group, then same turn grew.");
                    Require(follow.Mode == TimelineFollowMode.FollowingEnd && AtEnd(), aggregate
                        ? "expanding the actual aggregate heading must keep the growing reply within two DIPs of the measured bottom"
                        : "W1194 red: expanding the owned live work heading at the end must keep streamed reply at the measured bottom");
                }
            }
            finally { window.Close(); }

            void Apply(string name, params object?[] args) => typeof(ChatTurnViewModel).GetMethod(name, hidden)!.Invoke(live, args);
            bool AtEnd() => Math.Abs(scroll.ScrollBarMaximum.Y - scroll.Offset.Y) <= 2;
            ToggleButton? AggregateHeader() => timeline.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Name == "LiveTurnWorkDisclosure" && ReferenceEquals(button.DataContext, live));
            ToggleButton WaitForAggregate(bool expanded, string reason)
            {
                ToggleButton? liveButton = null;
                WaitFor(() => (liveButton = AggregateHeader()) is { } current && current.IsChecked == expanded && OwnsPointerHit(current), reason);
                return liveButton!;
            }
            Button? GroupHeader() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") && button.DataContext is TurnActivityGroupViewModel &&
                ReferenceEquals(button.FindAncestorOfType<TurnWorkLogView>()?.DataContext, live));
            bool GroupHeaderVisible() => GroupHeader() is { Bounds.Width: > 0, Bounds.Height: > 0 };
            bool OwnsPointerHit(Button button) => button.Bounds is { Width: > 0, Height: > 0 } &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } point &&
                window.InputHitTest(point) is Visual hit && (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit));
        }
    }
}
