using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTimelineMinimapWheel()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("minimap-wheel-fixture", "Fixture", "Minimap wheel", Selection);
        for (var i = 0; i < 8; i++)
            engine.AppendTurn(thread.ThreadId, $"Passive request {i}", $"Passive reply {i}", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var outer = timeline.FindControl<ScrollViewer>("MessageScroll")!;
        var minimap = timeline.FindControl<Grid>("MinimapArea")!;
        PointerWheelEventArgs? sampleWheel = null;
        minimap.AddHandler(InputElement.PointerWheelChangedEvent, (_, args) => sampleWheel = args,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        var fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var animating = typeof(MessagesTimeline).GetField("_scrollAnimating", fields)!;
        var inputTarget = typeof(MessagesTimeline).GetField("_inputScrollTarget", fields)!;
        // Retain the actual minimap and viewport event handlers. Fixed inert
        // content eliminates unrelated estimated-height shifts in virtualization.
        outer.Content = new Border { Height = 1500, Background = Brushes.Transparent };
        var window = new Window { Content = timeline, Width = 650, Height = 420 };
        window.Show();
        try
        {
            Pump(380);
            Require(minimap.IsEffectivelyVisible && outer.ScrollBarMaximum.Y > 500,
                "fixture displays the actual minimap beside a scrollable native viewport");
            var point = Center(minimap, window);
            const double start = 420;

            outer.Offset = new Vector(0, start);
            Pump(100);
            window.MouseWheel(point, new Vector(0, 0.5), default);
            Require(!(bool)animating.GetValue(timeline)!, "fractional minimap wheel uses the native viewport path, not easing");
            Pump(65);
            Require(outer.Offset.Y < start - 1, "fractional minimap wheel moves the timeline without waiting for a glide");

            outer.Offset = new Vector(0, start);
            Pump(100);
            Near(outer.Offset.Y, start, "the fixture starts with an exact native offset");
            var sample = sampleWheel ?? throw new InvalidOperationException("Missing the native minimap wheel event.");
            for (var i = 0; i < 2; i++)
            {
                // Raise both native routed events without Headless.MouseWheel
                // implicitly advancing the dispatcher between the notches.
                var wheel = new PointerWheelEventArgs(minimap, sample.Pointer, window, point,
                    sample.Timestamp, sample.GetCurrentPoint(window).Properties, KeyModifiers.None, new Vector(0, 1));
                minimap.RaiseEvent(wheel);
                Require(wheel.Handled, "the minimap handles discrete wheel input");
            }
            Require((bool)animating.GetValue(timeline)! && inputTarget.GetValue(timeline) is double,
                "discrete minimap wheel notches use the native glide");
            // Headless mouse delivery can pump frames before returning.
            // Assert the accumulated destination without fixing that phase.
            Near((double)inputTarget.GetValue(timeline)!, start - 100, "the native glide target accumulates both wheel notches");
            Require(outer.Offset.Y >= start - 102 && outer.Offset.Y <= start + 2,
                "the viewport remains within the native glide's endpoints");
            // The glide advances once per compositor callback, not by wall clock alone.
            var settle = Stopwatch.StartNew();
            while ((bool)animating.GetValue(timeline)! && settle.Elapsed < TimeSpan.FromSeconds(3))
                Pump(16);
            Require(!(bool)animating.GetValue(timeline)!,
                "the native glide completes within the frame budget");
            Near(outer.Offset.Y, start - 100, "two discrete minimap notches accumulate their full native distance");
            Require(!(bool)animating.GetValue(timeline)! && engine.GetThread(thread.ThreadId)!.Turns.Count == 8,
                "the completed glide does not change any underlying message");
        }
        finally { window.Close(); }
    }
}
