using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3TimelineWheelRouting()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("wheel-fixture", "Fixture", "Wheel routing", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var outer = timeline.FindControl<ScrollViewer>("MessageScroll")!;

        // Replace only the data surface with inert geometry. Real pointer events
        // still tunnel through the timeline and hit a native work-group viewport.
        var group = new WorkGroupScrollViewer
        {
            Height = 144,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            IsScrollChainingEnabled = true,
            Content = new Border
            {
                Height = 520,
                Background = Brushes.Transparent,
                Child = new TextBlock { Text = "Passive work steps fixture" }
            }
        };
        outer.Content = new StackPanel
        {
            Children = { new Border { Height = 335 }, group, new Border { Height = 650 } }
        };
        var window = new Window { Content = timeline, Width = 650, Height = 360 };
        window.Show();
        try
        {
            Pump(440);
            Require(outer.ScrollBarMaximum.Y > 400 && group.ScrollBarMaximum.Y > 100,
                "the timeline and nested work viewport both have real vertical overflow");

            var innerEnd = group.ScrollBarMaximum.Y;
            Check(80, 1, -1, 0);
            Check(80, -1, 1, 0);
            Check(0, -1, 1, 0);
            Check(innerEnd, 1, -1, 0);
            Check(0, 1, 0, -1);
            Check(innerEnd, -1, 0, 1);

            group.IsScrollChainingEnabled = false;
            Pump(80);
            Check(0, 1, 0, 0);
            Check(innerEnd, -1, 0, 0);
        }
        finally { window.Close(); }

        void Check(double innerStart, double wheelDelta, int innerDirection, int outerDirection)
        {
            const double outerStart = 260;
            outer.Offset = new Vector(0, outerStart);
            group.Offset = new Vector(0, innerStart);
            Pump(100);
            Near(outer.Offset.Y, outerStart, "outer wheel fixture positioning");
            Near(group.Offset.Y, innerStart, "nested wheel fixture positioning");
            var point = Center(group, window);
            window.MouseWheel(point, new Vector(0, wheelDelta), default);
            Pump(300);
            AssertMotion(group.Offset.Y - innerStart, innerDirection, "nested work viewport");
            AssertMotion(outer.Offset.Y - outerStart, outerDirection, "timeline viewport");
        }

        static void AssertMotion(double movement, int direction, string name)
        {
            Require(direction == 0 ? Math.Abs(movement) <= 2 : movement * direction > 4,
                $"{name}: expected direction {direction}, saw movement {movement}");
        }
    }
}
