using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTimelineHistoryPrefetch()
    {
        var (workspace, total) = CreatePerformanceTimeline();
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 730, Height = 495, Content = timeline };
        window.Show();
        try
        {
            Pump(350);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            var initial = workspace.ActiveTurns.Count;
            var initialModels = workspace.ActiveTurns.ToArray();
            Require(initial == TimelineHistoryPaging.InitialUserTurns && total > initial + TimelineHistoryPaging.EarlierUserTurns,
                "the native timeline initially has only the latest page and older history to load");
            Require(scroll.Offset.Y > 200 && list.GetRealizedContainers().Any(),
                "the actual measured timeline opens below the top with visible turns");
            Pump(120);
            Require(workspace.ActiveTurns.Count == initial, "the initial bottom-following layout does not prefetch history");

            // The browser frozen witness changes the actual scroller offset.
            // Do the same to native ScrollViewer, at a non-zero measured offset.
            var nextTop = Math.Max(120, Math.Min(scroll.Offset.Y - 300, 500));
            scroll.Offset = new Vector(scroll.Offset.X, nextTop);
            Pump(450);
            Require(workspace.ActiveTurns.Count > initial,
                "scrolling upward before the top wall auto-loads one older native history page without clicking");
            Require(workspace.ActiveTurns.Count == initial + TimelineHistoryPaging.EarlierUserTurns &&
                initialModels.SequenceEqual(workspace.ActiveTurns.Skip(TimelineHistoryPaging.EarlierUserTurns)),
                "one bounded page is prepended and all previously loaded turn models retain identity and order");
            Require(scroll.Offset.Y > 0, "prefetch preserves a position above the top wall");
            var afterFirst = workspace.ActiveTurns.Count;
            Pump(250);
            Require(workspace.ActiveTurns.Count == afterFirst, "anchor relayout cannot itself trigger another history page");

            // Native wheel input can then revise the viewport, without a hidden
            // click on the explicit button or an unexpected background page.
            var point = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), window)!.Value;
            var previous = scroll.Offset.Y;
            window.MouseWheel(point, new Vector(0, -1), default);
            Pump(300);
            Require(scroll.Offset.Y > previous && workspace.ActiveTurns.Count == afterFirst,
                "a real downward wheel moves normally and never auto-loads older history");

            // Set up just outside the prefetch zone, then cross it with the
            // real routed wheel rather than assigning the destination offset.
            Require(scroll.ScrollBarMaximum.Y > 1500, "the expanded native timeline can stage a wheel outside the near-top zone");
            scroll.Offset = new Vector(scroll.Offset.X, 800);
            Pump(180);
            Require(workspace.ActiveTurns.Count == afterFirst && scroll.Offset.Y > 700,
                "movement outside the near-top zone does not project a second page");
            window.MouseWheel(point, new Vector(0, 4), default);
            Pump(520);
            Require(workspace.ActiveTurns.Count == afterFirst + TimelineHistoryPaging.EarlierUserTurns,
                "a real upward wheel entering the near-top zone automatically prepends the next bounded page");

            var beforeTopWheel = workspace.ActiveTurns.ToArray();
            const BindingFlags viewModelMember = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MessagesTimeline).GetMethod("ApplyPassiveOffset", viewModelMember)!.Invoke(timeline, [0.0, null]);
            WaitFor(() => scroll.Offset.Y == 0 && FirstVisible() is not null,
                "the real passive layout positions this long history at its measured top without user intent");
            Pump(220);
            Require(scroll.Offset.Y == 0 && workspace.ActiveTurns.SequenceEqual(beforeTopWheel),
                "resting at the top is stable and does not automatically fetch history");
            Require(workspace.GetType().GetProperty("HasEarlierHistory", viewModelMember)?.GetValue(workspace) is true &&
                workspace.GetType().GetProperty("HasNewerHistory", viewModelMember)?.GetValue(workspace) is false,
                "the resting live-tail window still owns exactly the earlier-history direction");
            var oldAnchor = FirstVisible()!.Value;
            var topWheelPoint = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, scroll.Bounds.Height / 2), window)!.Value;
            Require(window.InputHitTest(topWheelPoint) is Visual hit &&
                (ReferenceEquals(hit, scroll) || scroll.IsVisualAncestorOf(hit)),
                "the upward wheel point hits the actual resting timeline viewport");
            window.MouseWheel(topWheelPoint, new Vector(0, 1), default);
            Pump(520);
            Require(workspace.ActiveTurns.Count == beforeTopWheel.Length + TimelineHistoryPaging.EarlierUserTurns &&
                beforeTopWheel.SequenceEqual(workspace.ActiveTurns.Skip(TimelineHistoryPaging.EarlierUserTurns)),
                "native timeline resting top old red: upward wheel at clamped offset zero must prepend one earlier page");
            var anchorIndex = workspace.ActiveTurns.IndexOf(oldAnchor.Turn);
            var preserved = list.ContainerFromIndex(anchorIndex)?.TranslatePoint(default, scroll);
            var firstAfter = FirstVisible();
            Console.WriteLine($"Native resting top anchor: index={anchorIndex}; previous Y={oldAnchor.Y:0.###}; actual Y={preserved?.Y:0.###}; first after={firstAfter?.Turn.Record.TurnId}; offset={scroll.Offset.Y:0.###}.");
            Require(preserved is { } anchored && anchored.Y >= oldAnchor.Y - 6 && anchored.Y <= oldAnchor.Y + 6,
                "the earlier page keeps the previously visible exact row at the same viewport position within layout tolerance");
            Pump(230);
            Require(workspace.ActiveTurns.Count == beforeTopWheel.Length + TimelineHistoryPaging.EarlierUserTurns,
                "the resulting anchor layout does not request a second page");

            (ChatTurnViewModel Turn, double Y)? FirstVisible()
            {
                return list.GetRealizedContainers().Select(row => (Row: row, Index: list.IndexFromContainer(row),
                        At: row.TranslatePoint(default, scroll)))
                    .Where(item => item.Index >= 0 && item.Index < workspace.ActiveTurns.Count && item.At is { } at &&
                        at.Y + item.Row.Bounds.Height > 0 && at.Y < scroll.Viewport.Height)
                    .OrderBy(item => item.Index)
                    .Select(item => ((ChatTurnViewModel, double)?)(workspace.ActiveTurns[item.Index], item.At!.Value.Y))
                    .FirstOrDefault();
            }

            // A distant seek creates a separately bounded detached window.
            // Its retained tail must never be evicted by automatic paging.
            var loaded = workspace.GetType().GetMethod("LoadEarlierHistory", viewModelMember)
                ?.Invoke(workspace, ["perf-turn-200"]);
            var hasTail = workspace.GetType().GetProperty("HasNewerHistory", viewModelMember)?.GetValue(workspace);
            Require(loaded is int loadedCount && loadedCount > 0 && hasTail is true,
                "the real native history projection has detached from the live tail after a distant seek");
            Pump(220);
            var detached = workspace.ActiveTurns.ToArray();
            Require(scroll.ScrollBarMaximum.Y > 1500, "the detached native window is long enough to scroll");
            scroll.Offset = new Vector(scroll.Offset.X, 830);
            Pump(200);
            Require(scroll.Offset.Y > 700, "the detached timeline starts the native wheel above the prefetch zone");
            window.MouseWheel(point, new Vector(0, 5), default);
            Pump(520);
            Require(scroll.Offset.Y is > 0 and < 700 && workspace.ActiveTurns.SequenceEqual(detached),
                "entering the near-top zone in a detached history window preserves its entire loaded tail");
        }
        finally { window.Close(); }
    }
}
