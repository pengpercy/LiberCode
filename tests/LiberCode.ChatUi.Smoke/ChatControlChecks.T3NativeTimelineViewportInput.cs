using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTimelineViewportInput()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("viewport-input-fixture", "Fixture", "Viewport input", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var outer = timeline.FindControl<ScrollViewer>("MessageScroll")!;
        var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow",
            BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timeline)!;
        var activated = 0;
        var action = new Button { Content = "Inert fixture action" };
        action.Click += (_, _) => activated++;
        outer.AllowAutoHide = false;
        outer.Background = Brushes.Transparent;
        outer.Content = new StackPanel { Children = { action, new Border { Height = 1000 } } };
        var window = new Window { Content = timeline, Width = 625, Height = 410 };
        window.Show();
        try
        {
            Pump(340);
            Require(outer.ScrollBarMaximum.Y > 300, "fixture uses an actual native overflowing scroll surface");
            policy.FollowEnd();
            var blank = outer.TranslatePoint(new Point(6, 35), window) ??
                throw new InvalidOperationException("Unrealized timeline fixture.");
            window.MouseMove(blank);
            window.MouseDown(blank, MouseButton.Left);
            Require(policy.Mode == TimelineFollowMode.FollowingEnd, "blank padding press leaves following untouched");
            window.MouseUp(blank, MouseButton.Left);
            var scrollBar = outer.GetVisualDescendants().OfType<ScrollBar>().Single(bar =>
                bar.Orientation == Orientation.Vertical && bar.IsEffectivelyVisible);
            var scrollPoint = Center(scrollBar, window);
            window.MouseMove(scrollPoint);
            window.MouseDown(scrollPoint, MouseButton.Left);
            Require(policy.Mode == TimelineFollowMode.FreeScrolling, "the same real pointer device releases follow on the actual scrollbar");
            window.MouseUp(scrollPoint, MouseButton.Left);
            Pump(220);

            outer.Offset = default;
            Pump(75);
            Require(action.Focus(), "focus the inert child control, not application content");
            var prior = outer.Offset.Y;
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Pump(90);
            Require(activated == 1, "Space still activates the keyboard-focused child exactly once");
            Near(outer.Offset.Y, prior, "a child button's Space does not navigate the viewport");
            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "all input remains within the view fixture");
        }
        finally { window.Close(); }
    }
}
