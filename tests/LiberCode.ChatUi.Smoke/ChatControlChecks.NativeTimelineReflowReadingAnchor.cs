using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTimelineReflowReadingAnchor()
    {
        const string tallId = "reflow-tall";
        var reading = TimelineFollowPolicy.NewTurnInset;
        var engine = new InMemoryOrchestrationEngine();
        var initial = engine.CreateThread("reflow-fixture", "Fixture", "Reading reflow", Selection);
        var passage = string.Join(" ", Enumerable.Repeat(
            "A careful reader should keep their place when a long answer wraps to fit a narrower window.", 6));
        var tall = string.Join("\n\n", Enumerable.Repeat(passage, 15));
        var thread = initial with { Turns = [Turn("reflow-before", "Earlier response."),
            Turn(tallId, tall), Turn("reflow-after", "Later response."), Turn("reflow-end", "Final response.")] };
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Width = 960, Height = 460, Content = timeline };
        var follow = (TimelineFollowPolicy)typeof(MessagesTimeline)
            .GetField("_follow", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(timeline)!;
        window.Show();
        try
        {
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            WaitFor(() => scroll.Viewport.Width > 700 && scroll.Viewport.Height > 180 &&
                scroll.ScrollBarMaximum.Y > 400 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 2 &&
                Geometry() is { Height: > 800 }, "the mounted wide timeline realizes and follows the actual long reply");
            window.MouseWheel(Center(scroll, window), new Vector(0, 4), default);
            WaitFor(() => follow.Mode == TimelineFollowMode.FreeScrolling && Geometry() is { Height: > 800 },
                "physical upward wheel leaves latest while keeping the long reply mounted");
            Pump(300);
            // Route all positioning through the actual native wheel so owned virtual
            // layout and navigation settle together before measuring the next step.
            for (var attempt = 0; attempt < 12; attempt++)
            {
                if (Geometry() is not { } mounted)
                    throw new InvalidOperationException("The wide reply was virtualized before positioning.");
                if (mounted.Y < 0 && Math.Abs(Ratio(mounted) - .75) < .035) break;
                var pixels = mounted.Y + .75 * mounted.Height - reading;
                var target = scroll.Offset.Y + pixels;
                Require(target >= 10 && target < scroll.ScrollBarMaximum.Y - 40,
                    "the wide reading point is not clamped to the end");
                var steps = -Math.Clamp((int)Math.Round(pixels / 50, MidpointRounding.AwayFromZero), -4, 4);
                if (steps == 0) steps = pixels > 0 ? -1 : 1;
                var prior = scroll.Offset.Y;
                window.MouseWheel(Center(scroll, window), new Vector(0, steps), default);
                WaitFor(() => Math.Abs(scroll.Offset.Y - prior) > 2,
                    "the native wheel step moves the same timeline viewport");
                Pump(320);
            }
            Require(Geometry() is { } parked && parked.Y < 0 && Math.Abs(Ratio(parked) - .75) < .035 &&
                follow.Mode == TimelineFollowMode.FreeScrolling,
                "real native wheel action parks the reading line inside the same long reply");
            Pump(400);
            var before = Geometry() ?? throw new InvalidOperationException("The wide anchor was virtualized during input settlement.");
            var oldRatio = Ratio(before);
            var oldWidth = list.Bounds.Width;
            var originalThread = workspace.ActiveThread;
            var order = new[] { "reflow-before", tallId, "reflow-after", "reflow-end" };
            Require(oldRatio is > .71 and < .79 && before.Y < 0 && originalThread?.ThreadId == thread.ThreadId &&
                workspace.ActiveTurns.Select(row => row.Record.TurnId).SequenceEqual(order) &&
                follow.Mode == TimelineFollowMode.FreeScrolling, "wide-layout preflight preserves the exact owned reading point");
            Console.WriteLine("Native reflow preflight: physical wheel and the wide reading line are inside the same tall reply.");

            Resize(530, width => width < oldWidth - 150, height => height > before.Height * 1.25);
            var after = Geometry() ?? throw new InvalidOperationException("The narrow reply was virtualized before observation.");
            var afterRatio = Ratio(after);
            CheckStillOwned(after);
            if (Math.Abs(afterRatio - oldRatio) >= .10)
                Console.WriteLine("Native reflow old outcome: width change moved the reading line within the same tall reply.");
            Require(Math.Abs(afterRatio - oldRatio) < .035 && Math.Abs(after.Y - before.Y) > 70,
                "Native reflow red: same-thread width change must preserve the reading fraction within the long reply.");

            Resize(960, width => Math.Abs(width - oldWidth) < 2, height => Math.Abs(height - before.Height) < 4);
            var back = Geometry() ?? throw new InvalidOperationException("The widened reply was virtualized before observation.");
            CheckStillOwned(back);
            Require(Math.Abs(Ratio(back) - oldRatio) < .035,
                "widening again still preserves the same relative reading line");
            Console.WriteLine("Native reflow reading anchor: real narrow and wide window reflow preserved the long reply fraction.");

            void Resize(double width, Func<double, bool> checkWidth, Func<double, bool> checkHeight)
            {
                window.Width = width;
                window.UpdateLayout();
                WaitFor(() => checkWidth(list.Bounds.Width) && Geometry() is { } g && checkHeight(g.Height),
                    "resizing the actual window materially rewraps the same mounted reply");
                Pump(450);
            }

            void CheckStillOwned((double Y, double Height) g) => Require(
                ReferenceEquals(workspace.ActiveThread, originalThread) &&
                workspace.ActiveTurns.Select(row => row.Record.TurnId).SequenceEqual(order) &&
                g.Y < 0 && Ratio(g) is > 0 and < 1 && follow.Mode == TimelineFollowMode.FreeScrolling &&
                scroll.Offset.Y > 10 && scroll.Offset.Y < scroll.ScrollBarMaximum.Y - 40,
                "the same thread and tall row remain mounted and free-scrolled after real width reflow");

            (double Y, double Height)? Geometry()
            {
                foreach (var row in list.GetRealizedContainers())
                    if (row.DataContext is ChatTurnViewModel vm && vm.Record.TurnId == tallId &&
                        row.TranslatePoint(default, scroll) is { } p && double.IsFinite(p.Y) && double.IsFinite(row.Bounds.Height))
                        return (p.Y, row.Bounds.Height);
                return null;
            }

            double Ratio((double Y, double Height) g) => (reading - g.Y) / g.Height;
        }
        finally { window.Close(); }

        static ChatTurnRecord Turn(string id, string response) => new(id, "Fixture request", response,
            "Fixture", "Offline", "", Time, [], [], Execution: new(Selection, null, null));
    }
}
