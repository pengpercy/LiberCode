using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeStreamingRestoreHandoff()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Streaming viewport", Selection);
        var workspace = CreateT3UiWorkspace(engine, thread);
        var turns = workspace.ActiveTurns;
        for (var i = 0; i < 5; i++)
            turns.Add(new(new($"older-{i}", $"Fixture request {i}", "Fixture reply", "Fixture", "Offline",
                "", Time, [], [], Execution: new(Selection, null, null))));
        var streaming = new ChatTurnViewModel(new("moving-tail", "Fixture question", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = true, StreamingText = "First paragraph" };
        turns.Add(streaming);

        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Content = timeline, Width = 660, Height = 400 };
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var pendingJump = typeof(MessagesTimeline).GetField("_jumpIndex", flags)!;
        var follow = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", flags)!.GetValue(timeline)!;
        window.Show();
        try
        {
            streaming.StreamingText += "\n\nGrowth during opening.";
            Pump(400);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var initialEnd = scroll.ScrollBarMaximum.Y;
            Require(initialEnd > 0 && pendingJump.GetValue(timeline) is null && follow.Mode == TimelineFollowMode.FollowingEnd,
                "opening correction releases the viewport to ordinary follow while the projected row is still live");

            for (var step = 0; step < 3; step++)
            {
                streaming.StreamingText += "\n\n" + string.Join("\n\n",
                    Enumerable.Range(0, 8).Select(i => $"Synthetic paragraph {step}-{i}."));
                Pump(155);
            }
            var end = scroll.ScrollBarMaximum.Y;
            Require(end > initialEnd && Math.Abs(scroll.Offset.Y - end) <= 3 &&
                pendingJump.GetValue(timeline) is null && follow.Mode == TimelineFollowMode.FollowingEnd,
                $"passive extent changes follow the new tail without reacquiring restore ownership; end {end}, offset {scroll.Offset.Y}, mode {follow.Mode}, restore {pendingJump.GetValue(timeline)}");
            Require(streaming.IsLive && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "fixture growth stays a local rendering projection; no request was sent or stored");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 streaming restore: finite opening correction hands off to native passive tail tracking.");
    }
}
