using Avalonia;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3TimelineNewTurnAnchor()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("anchor-fixture", "Fixture", "Turn anchoring", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var timeline = new MessagesTimeline { DataContext = workspace };
        var window = new Window { Content = timeline, Width = 660, Height = 400 };
        var policy = (TimelineFollowPolicy)typeof(MessagesTimeline)
            .GetField("_follow", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timeline)!;
        window.Show();
        try
        {
            Pump(350);
            var rows = workspace.ActiveTurns;
            Require(rows.Count == 0 && policy.AnchorKey is null, "opening an empty view does not anchor a prompt");

            // These are passive projected records, not composer submissions.
            for (var i = 0; i < 12; i++)
                rows.Add(Project($"old-{i}", $"Restored request {i}", live: false));
            Pump(400);
            Require(policy.Mode == TimelineFollowMode.FollowingEnd && policy.AnchorKey is null,
                "loading stored history does not frame an old request as new");

            rows.Add(Project("new-turn", "", live: true));
            Pump(340);
            Require(policy.AnchorKey is null, "a live placeholder without a user message is not framed");
            var prompt = Project("new-turn", "New fixture request", live: true);
            rows[^1] = prompt;
            Pump(650);
            Require(policy.Mode == TimelineFollowMode.AnchoringNewTurn && policy.AnchorKey == "new-turn",
                "the first visible prompt of the same new turn becomes the anchor");

            var outer = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            var bubble = timeline.GetVisualDescendants().OfType<Border>().Single(x =>
                x.Name == "SearchUserMessage" && x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, prompt));
            var inset = bubble.TranslatePoint(default, outer)?.Y;
            Require(inset is >= 0 && inset < 85, $"the new user message is visibly near the viewport top: {inset}");

            policy.UserOffsetChanged(atEnd: true);
            // Re-observe the same realized row directly while at FollowEnd. A
            // real prepended history page also changes layout/offset and can
            // legitimately transition into FreeScrolling before the callback.
            typeof(MessagesTimeline).GetMethod("ObserveNewLiveTurn", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(timeline, null);
            Require(policy.Mode == TimelineFollowMode.FollowingEnd && policy.AnchorKey is null,
                "observing the same run again never consumes a second anchor");
        }
        finally { window.Close(); }

        static ChatTurnViewModel Project(string id, string prompt, bool live) =>
            new(new ChatTurnRecord(id, prompt, live ? "" : "Stored response", "Fixture", "Offline",
                "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = live };
    }
}
