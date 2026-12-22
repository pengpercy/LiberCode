using Avalonia;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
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
        NativeQueuedTimelineNewTurnAnchor();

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

    private static void NativeQueuedTimelineNewTurnAnchor()
    {
        // Frozen e51cc50c396db8f7. Use the ordinary desktop transition on the
        // one mounted turn as queue delivery starts; no provider process.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "queued-timeline-anchor-owner";
        const string turnId = "exact-queued-timeline-axis";
        const string text = "The real queued prompt has started.";
        foreach (var (queuedAtMount, leaveTail) in new[] { (true, false), (false, false), (true, true) })
        {
            using var fixture = new TempInspectorFindDirectory();
            var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "workspace.sqlite"));
            store.WriteSettings([("project.location:" + project, checkout),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var owner = store.CreateThread(project, "Fixture", "Owned queued timeline", Selection);
            for (var index = 0; index < 6; index++)
                store.AppendTurn(owner.ThreadId, $"Restored earlier request {index}",
                    string.Join(Environment.NewLine, Enumerable.Repeat("Stored earlier response", 24)), Selection);
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = workspace.Threads.Single(row => row.ThreadId == owner.ThreadId);
            var queueId = Guid.NewGuid();
            var pending = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Starting,
                Started: false, ComposerQueueId: queueId);
            var sameTurn = new ChatTurnViewModel(new ChatTurnRecord(turnId, text, "", "Fixture", "Offline",
                "", Time, [], [], Execution: pending)) { IsLive = true };
            if (queuedAtMount) workspace.ActiveTurns.Add(sameTurn);
            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 880, Height = 430, Content = timeline };
            var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", hidden)!.GetValue(timeline)!;
            var setExecution = typeof(ChatTurnViewModel).GetMethod("SetExecution", hidden)!;
            try
            {
                window.Show();
                window.Activate();
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                WaitFor(() => window.IsActive && policy.ThreadId == owner.ThreadId &&
                    scroll.IsEffectivelyVisible && scroll.Bounds.Height > 100 && scroll.ScrollBarMaximum.Y > 100,
                    "the real mounted local timeline shows long stored history and has a scrolling viewport");
                if (!queuedAtMount) workspace.ActiveTurns.Add(sameTurn);
                Pump(420);
                Require(ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), sameTurn) &&
                    sameTurn.Record.Execution is { Started: false, Status: ThreadStatus.Starting } before &&
                    before.ComposerQueueId == queueId && sameTurn.IsLive &&
                    policy.Mode == TimelineFollowMode.FollowingEnd && policy.AnchorKey is null,
                    "the exact live pending queue row retains ordinary following, without a premature viewport anchor");

                var collectionChanges = 0;
                workspace.ActiveTurns.CollectionChanged += (_, _) => collectionChanges++;
                var visit = policy.Visit;
                var running = pending with { Started = true, Status = ThreadStatus.Running };
                if (leaveTail)
                {
                    var viewportPoint = Center(scroll, window);
                    window.MouseWheel(viewportPoint, new Vector(0, 5), default);
                    // Let the real wheel animation and viewport recording finish
                    // before capturing the reading position we must retain.
                    Pump(420);
                    Require(policy.Mode == TimelineFollowMode.FreeScrolling && policy.AnchorKey is null &&
                        scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 60,
                        "deliberate native wheel navigation leaves the tail while this exact row is still pending");
                    var list = timeline.FindControl<ItemsControl>("TurnList")!;
                    var reading = VisibleHistoryRows().OrderByDescending(row => row.Coverage).First();
                    var readingOffset = scroll.Offset.Y;
                    var beforeMax = scroll.ScrollBarMaximum.Y;
                    setExecution.Invoke(sameTurn, [running]);
                    Pump(420);
                    var after = VisibleHistoryRows().Where(row => ReferenceEquals(row.Row, reading.Row)).ToArray();
                    var afterY = after.Length == 1 ? after[0].Y : double.NaN;
                    Console.WriteLine($"Queued off-tail: {policy.Mode}/{policy.AnchorKey ?? "none"}, " +
                        $"offset {readingOffset:F1} → {scroll.Offset.Y:F1} (max {beforeMax:F1} → {scroll.ScrollBarMaximum.Y:F1}), " +
                        $"history {reading.Row.Record.TurnId} at {reading.Y:F1} → {afterY:F1}.");
                    Require(policy.Visit == visit && policy.Mode == TimelineFollowMode.FreeScrolling &&
                        policy.AnchorKey is null && Math.Abs(afterY - reading.Y) <= 3 &&
                        sameTurn.Record.Execution is { Started: true } started && started.ComposerQueueId == queueId &&
                        ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), sameTurn) && collectionChanges == 0,
                        "starting the exact queued row cannot take the reader off their deliberately preserved viewport");

                    IEnumerable<(ChatTurnViewModel Row, double Y, double Coverage)> VisibleHistoryRows()
                    {
                        foreach (var container in list.GetRealizedContainers())
                            if (container.DataContext is ChatTurnViewModel { IsLive: false } model &&
                                container.TranslatePoint(default, scroll) is { Y: var y })
                            {
                                var coverage = Math.Min(y + container.Bounds.Height, scroll.Bounds.Height) - Math.Max(0, y);
                                if (coverage > 0) yield return (model, y, coverage);
                            }
                    }
                    Console.WriteLine("Native queued timeline anchor: pending start respected physical off-tail navigation.");
                    continue;
                }
                setExecution.Invoke(sameTurn, [running]);
                WaitFor(() => policy.Visit == visit && policy.Mode == TimelineFollowMode.AnchoringNewTurn &&
                    policy.AnchorKey == turnId && MountedPromptY() is >= 0 and < 85,
                    "native queued semantic red: the same mounted row becomes the near-top prompt anchor only when the local queued turn enters its started state");
                Require(collectionChanges == 0 && ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), sameTurn) &&
                    sameTurn.Record.Execution?.ComposerQueueId == queueId &&
                    store.GetThread(owner.ThreadId)?.Turns.Count == 6 && store.ReadComposerQueue().Count == 0,
                    "the one existing row was observed via execution change, not replaced or dispatched by the fixture");

                policy.UserOffsetChanged(atEnd: true);
                setExecution.Invoke(sameTurn, [running with { UserMessageAt = DateTimeOffset.UtcNow }]);
                Pump(220);
                Require(policy.Visit == visit && policy.Mode == TimelineFollowMode.FollowingEnd && policy.AnchorKey is null &&
                    ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), sameTurn) && sameTurn.IsLive,
                    "a repeated update on the already started same queue row cannot consume another anchor");
                Console.WriteLine($"Native queued timeline anchor: real pending-to-started transition, one exact prompt (queued at mount: {queuedAtMount}).");

                double? MountedPromptY() => timeline.GetVisualDescendants().OfType<Border>().SingleOrDefault(bubble =>
                    bubble.Name == "SearchUserMessage" && bubble.IsEffectivelyVisible &&
                    ReferenceEquals(bubble.DataContext, sameTurn))?.TranslatePoint(default, scroll)?.Y;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            }
        }
    }
}
