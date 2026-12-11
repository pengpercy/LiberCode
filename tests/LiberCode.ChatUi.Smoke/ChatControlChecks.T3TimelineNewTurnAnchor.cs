using Avalonia;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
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
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var layout = new Grid { ColumnDefinitions = new("300,*"), Children = { sidebar, timeline } };
        Grid.SetColumn(timeline, 1);
        var window = new Window { Content = layout, Width = 960, Height = 400 };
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

            CheckSessionScroll(outer);
        }
        finally { window.Close(); }

        void CheckSessionScroll(ScrollViewer scroll)
        {
            var first = History("scroll-a", 9, 20);
            var second = History("scroll-b", 6, 45);
            workspace.Threads.Add(first);
            workspace.Threads.Add(second);
            workspace.ActiveThread = first;
            Pump(240);
            Require(AtLatest(), "opening a stored conversation settles on its latest turn");

            window.MouseWheel(Center(scroll, window), new Vector(0, 4), default);
            Pump(280);
            Require(policy.Mode == TimelineFollowMode.FreeScrolling && !AtLatest(),
                "scrolling up remembers a reading position away from the latest turn");
            var list = timeline.FindControl<ItemsControl>("TurnList")!;
            var reading = list.GetRealizedContainers().OrderBy(list.IndexFromContainer).First(row =>
                row.TranslatePoint(default, scroll) is { } point && point.Y + row.Bounds.Height > 24);
            var turnId = ((ChatTurnViewModel)reading.DataContext!).Record.TurnId;
            var readingY = reading.TranslatePoint(default, scroll)!.Value.Y;
            var opening = timeline.FindControl<Grid>("ConversationOpening")!;
            Open(second);
            window.UpdateLayout();
            var skeletonStack = opening.Children.OfType<StackPanel>().Single();
            Require(workspace.ActiveThread?.ThreadId == second.ThreadId && opening.IsVisible && !list.IsVisible &&
                skeletonStack.Children.Count >= 4 && opening.Bounds.Height >= scroll.Bounds.Height - 80,
                "a sidebar click selects the new thread and shows a viewport-filling multi-group skeleton before realizing the transcript");
            Pump(240);
            Require(!opening.IsVisible && list.IsVisible && AtLatest(),
                "opening another conversation reveals its own transcript and follows its latest turn");
            Open(first);
            Pump(240);
            var restored = list.GetRealizedContainers().FirstOrDefault(row =>
                row.DataContext is ChatTurnViewModel model && model.Record.TurnId == turnId);
            Require(restored is not null && policy.Mode == TimelineFollowMode.FreeScrolling,
                "reopening a conversation restores the same reading anchor");
            Near(restored!.TranslatePoint(default, scroll)!.Value.Y, readingY, "the reading anchor stays at the same viewport position");

            Open(second);
            window.UpdateLayout();
            Require(opening.IsVisible, "the first switch still has a pending presentation before the next animation frame");
            Open(first);
            Pump(240);
            Require(workspace.ActiveThread?.ThreadId == first.ThreadId && !opening.IsVisible && list.IsVisible &&
                list.GetRealizedContainers().Any(row => row.DataContext is ChatTurnViewModel model && model.Record.TurnId == turnId),
                "a delayed view update from an earlier click cannot replace the current conversation");

            void Open(ThreadRecord record) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == record.ThreadId)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            bool AtLatest() => scroll.ScrollBarMaximum.Y > 300 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 2;

            ThreadRecord History(string id, int count, int lines) => thread with
            {
                ThreadId = id,
                Turns = Enumerable.Range(0, count).Select(index => new ChatTurnRecord($"{id}-{index}",
                    $"Request {index}", string.Join('\n', Enumerable.Repeat("Stored response line  ", lines)),
                    "Fixture", "Offline", "", Time, [], [], Execution: new(Selection, null, null))).ToArray()
            };
        }

        static ChatTurnViewModel Project(string id, string prompt, bool live) =>
            new(new ChatTurnRecord(id, prompt, live ? "" : "Stored response", "Fixture", "Offline",
                "", Time, [], [], Execution: new(Selection, null, null))) { IsLive = live };
    }
}
