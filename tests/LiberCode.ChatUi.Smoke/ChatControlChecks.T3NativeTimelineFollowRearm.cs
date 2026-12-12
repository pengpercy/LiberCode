using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTimelineFollowRearm()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("follow-rearm-fixture", "Fixture", "Live-tail rearm", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
        var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(timeline)!;
        scroll.AllowAutoHide = false;
        scroll.Background = Brushes.Transparent;
        scroll.Content = new Border { Height = 1800, Background = Brushes.Transparent };
        var window = new Window { Content = timeline, Width = 630, Height = 420 };
        window.Show();
        try
        {
            Pump(280);
            scroll.ScrollToEnd();
            Pump(140);
            Require(scroll.ScrollBarMaximum.Y > 800 && AtEnd() && policy.Mode == TimelineFollowMode.FollowingEnd,
                "the actual mounted timeline is following its measured native end");
            var scrollBar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(candidate =>
                candidate.Orientation == Orientation.Vertical && candidate.IsEffectivelyVisible);
            var thumb = scrollBar.GetVisualDescendants().OfType<Thumb>().Single(candidate =>
                candidate.IsEffectivelyVisible && candidate.Bounds.Height > 0);
            var thumbPoint = Center(thumb, window);
            window.MouseMove(thumbPoint);
            window.MouseDown(thumbPoint, MouseButton.Left);
            window.MouseUp(thumbPoint, MouseButton.Left);
            Pump(100);
            Require(AtEnd() && policy.Mode == TimelineFollowMode.FreeScrolling,
                "a real thumb press releases live following without leaving the measured end");

            var wheelPoint = scroll.TranslatePoint(new Point(scroll.Bounds.Width * 0.4, scroll.Bounds.Height * 0.45), window)!.Value;
            window.MouseWheel(wheelPoint, new Vector(0, -1), default);
            Pump(160);
            Require(AtEnd() && policy.Mode == TimelineFollowMode.FreeScrolling && !policy.TryAnchor("unsolicited live turn"),
                "a native downward wheel at the still-released end cannot re-arm live following");

            window.MouseWheel(wheelPoint, new Vector(0, 3), default);
            Pump(300);
            Require(!AtEnd() && policy.Mode == TimelineFollowMode.FreeScrolling,
                "the actual viewport leaves the end while continuing to browse");
            window.MouseWheel(wheelPoint, new Vector(0, -5), default);
            Pump(300);
            Require(AtEnd() && policy.Mode == TimelineFollowMode.FollowingEnd && policy.TryAnchor("next live turn"),
                "returning after that actual departure re-arms the next live turn");
        }
        finally { window.Close(); }

        bool AtEnd() => scroll.ScrollBarMaximum.Y - scroll.Offset.Y < 1;
    }
}
