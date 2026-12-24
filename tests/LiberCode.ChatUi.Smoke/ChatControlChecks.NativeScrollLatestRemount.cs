using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeScrollLatestRemount()
    {
        // Frozen MessagesTimeline.browser.test.tsx:1158 / b06ad7a42b749e2b.
        // Native turn pairs, actual wheel-created row 4 position, ordinary
        // sidebar remount and mounted scroll-to-latest/next-turn affordances.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "scroll-latest-remount";
        var fixture = Directory.CreateTempSubdirectory("scroll-latest-remount-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.sqlite"));
            store.WriteSettings([("project.location:" + project, fixture.CreateSubdirectory("checkout").FullName),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var home = store.CreateThread(project, "Fixture", "Short home", Selection);
            store.AppendTurn(home.ThreadId, "Home question", "Short answer", Selection);
            var target = store.CreateThread(project, "Fixture", "Remembered conversation", Selection);
            var ids = new string[16];
            for (var i = 0; i < ids.Length; i++)
                ids[i] = store.AppendTurn(target.ThreadId, $"Question {i}",
                    $"Answer {i}\n\n" + string.Concat(Enumerable.Repeat("Saved line\n\n", 5)), Selection).TurnId;
            var before = History();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "workspace.sqlite"));
            var vm = new MainWindowViewModel(store) { IsRightPanelOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == home.ThreadId);
            var window = new MainWindow { Width = 1120, Height = 640, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var list = timeline.FindControl<ItemsControl>("TurnList")!;
                var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
                var opening = timeline.FindControl<Grid>("ConversationOpening")!;
                var latest = timeline.FindControl<Border>("ScrollLatest")!;
                var latestButton = (Button)latest.Child!;
                var next = timeline.FindControl<Button>("MinimapNext")!;
                var policy = (TimelineFollowPolicy)typeof(MessagesTimeline).GetField("_follow", hidden)!.GetValue(timeline)!;
                WaitFor(() => IsOpen(home.ThreadId) && SidebarButton(target.ThreadId) is not null,
                    "the real home and visible remembered-conversation destination are mounted");
                OpenSidebar(target.ThreadId);
                WaitFor(() => IsOpen(target.ThreadId) && scroll.ScrollBarMaximum.Y > 100 &&
                    AtEnd() && policy.Peek(target.ThreadId) is { AtEnd: true },
                    "ordinary opening shows the latest portion of the sixteen saved native turn pairs");

                // The position is generated only by actual wheel events, not
                // by assigning offset, calling any jump or seeding policy.
                for (var step = 0; step < 150; step++)
                {
                    if (policy.Peek(target.ThreadId) is { AtEnd: false, TurnId: var rowId } &&
                        rowId == ids[4] && RowY(rowId) is not null) break;
                    var previous = policy.Peek(target.ThreadId);
                    var index = previous is not null ? Array.IndexOf(ids, previous.TurnId) : -1;
                    var delta = index >= 0 && index < 4 ? -1 : index > 6 || index < 0 ? 4 : 1;
                    Wheel(delta);
                    Pump(220);
                }
                Pump(300);
                var remembered = policy.Peek(target.ThreadId);
                Require(remembered is { AtEnd: false } && remembered.TurnId == ids[4] &&
                    policy.Mode == TimelineFollowMode.FreeScrolling && RowY(ids[4]) is { } oldY &&
                    Math.Abs(oldY - remembered.RowY) <= 3 && scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 100,
                    "actual wheel records the exact row 4 reading position, away from the latest saved turn");
                var saved = remembered!;
                OpenSidebar(home.ThreadId);
                WaitFor(() => IsOpen(home.ThreadId) && AtEnd(), "actual sidebar switches to the independent short home");
                Require(!latest.IsEffectivelyVisible && policy.Peek(target.ThreadId) == saved,
                    "short home has no tail affordance and the departed target's real reading position is intact");

                OpenSidebar(target.ThreadId);
                WaitFor(() => IsOpen(target.ThreadId) && RowY(ids[4]) is { } y &&
                    Math.Abs(y - saved.RowY) <= 3 && policy.Mode == TimelineFollowMode.FreeScrolling,
                    "ordinary sidebar remount restores the exact off-tail reading row at its saved visible position");
                Pump(400);
                Require(IsOpen(target.ThreadId) && RowY(ids[4]) is { } restoredY &&
                    Math.Abs(restoredY - saved.RowY) <= 3 && !AtEnd() &&
                    policy.Peek(target.ThreadId) is { AtEnd: false, TurnId: var restored } && restored == ids[4] &&
                    scroll.ScrollBarMaximum.Y - scroll.Offset.Y > 100 && Immutable(),
                    "actual remount has a measurable off-tail row 4, without changing storage");
                Console.WriteLine("Native ScrollLatest remount preflight: physical wheel remembered row 4, actual sidebar restored exact off-tail row, source unchanged.");

                // The small minimap turn controls use hover/focus opacity in the
                // native UI. Check the real mounted/enabled control, not opacity
                // or a detached model flag. ScrollLatest must be a pointer hit.
                var latestVisible = latest.IsEffectivelyVisible && latestButton.IsEffectivelyVisible;
                var latestEnabled = latestButton.IsEffectivelyEnabled;
                var latestHit = Hit(latestButton) is not null;
                var nextMounted = next.IsAttachedToVisualTree() && next.IsEffectivelyVisible &&
                    next.Bounds.Width > 0 && next.Bounds.Height > 0;
                var nextEnabled = next.IsEffectivelyEnabled;
                Console.WriteLine($"Native ScrollLatest remount affordances: latestVisible={latestVisible}; latestEnabled={latestEnabled}; latestHit={latestHit}; nextMounted={nextMounted}; nextEnabled={nextEnabled}.");
                Require(latestVisible && latestEnabled && latestHit && nextMounted && nextEnabled,
                    "ScrollLatest remount red: actual off-tail restored conversation must offer scroll-to-latest and enabled next turn.");
                var beforeTail = scroll.Offset.Y;
                var point = Hit(latestButton)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => IsOpen(target.ThreadId) && AtEnd() && RowVisible(ids[^1]) &&
                    scroll.Offset.Y > beforeTail + 100 && !latest.IsEffectivelyVisible && !next.IsEffectivelyEnabled &&
                    policy.Mode == TimelineFollowMode.FollowingEnd,
                    "real pointer click reaches the latest rendered turn and hides ScrollLatest/disables Next turn");
                Pump(300);
                Require(AtEnd() && !latest.IsEffectivelyVisible && !next.IsEffectivelyEnabled && RowVisible(ids[^1]) &&
                    Immutable(), "tail affordances stay retired after layout without changing stored source");

                for (var step = 0; step < 18 && AtEnd(); step++)
                {
                    Wheel(4);
                    Pump(220);
                }
                WaitFor(() => !AtEnd() && policy.Mode == TimelineFollowMode.FreeScrolling &&
                    latest.IsEffectivelyVisible && Hit(latestButton) is not null && next.IsEffectivelyEnabled,
                    "ordinary upward wheel leaves the tail and reveals the mounted latest/next affordances again");
                Pump(300);
                Require(!AtEnd() && latest.IsEffectivelyVisible && Hit(latestButton) is not null &&
                    next.IsEffectivelyEnabled && IsOpen(target.ThreadId) && Immutable(),
                    "return-to-tail affordances remain available in the same unchanged conversation");
                Console.WriteLine("Native ScrollLatest remount accepted: actual restored row4 latest+next enabled, physical return to tail hides/disables, wheel reveals again, source unchanged.");

                bool AtEnd() => scroll.ScrollBarMaximum.Y - scroll.Offset.Y <= 2;
                bool IsOpen(string id) => window.IsActive && vm.ActiveThread?.ThreadId == id &&
                    policy.ThreadId == id && !opening.IsVisible && list.IsEffectivelyVisible && Viewport() is not null;
                Button? SidebarButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 &&
                    button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
                void OpenSidebar(string id)
                {
                    WaitFor(() => SidebarButton(id) is not null, "the exact actual sidebar thread row is mounted");
                    var button = SidebarButton(id)!;
                    WaitFor(() => Hit(button) is not null, "the exact sidebar row is a real pointer target");
                    var position = Hit(button)!.Value;
                    window.MouseMove(position);
                    window.MouseDown(position, MouseButton.Left);
                    window.MouseUp(position, MouseButton.Left);
                    Pump(110);
                }
                ScrollContentPresenter? Viewport() => scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault(p =>
                    ReferenceEquals(p.FindAncestorOfType<ScrollViewer>(), scroll) && p.Bounds.Height > 0 && p.Bounds.Width > 0);
                void Wheel(double delta)
                {
                    var viewport = Viewport() ?? throw new InvalidOperationException("native timeline viewport missing");
                    // Keep the pointer inside transcript content rather than the
                    // bottom-centered ScrollLatest overlay or minimap rail.
                    var position = viewport.TranslatePoint(new Point(viewport.Bounds.Width * .72, viewport.Bounds.Height * .38), window)
                        ?? throw new InvalidOperationException("timeline viewport cannot translate pointer");
                    window.MouseWheel(position, new Vector(0, delta), RawInputModifiers.None);
                }
                Control? Row(string id) => list.GetRealizedContainers().FirstOrDefault(row =>
                    row.DataContext is ChatTurnViewModel turn && turn.Record.TurnId == id);
                double? RowY(string id) => Row(id)?.TranslatePoint(default, scroll)?.Y;
                bool RowVisible(string id) => Row(id) is { } row && Viewport() is { } clip &&
                    row.TranslatePoint(default, clip) is { } pt && pt.Y < clip.Bounds.Height && pt.Y + row.Bounds.Height > 0;
                Point? Hit(Button button)
                {
                    if (!button.IsAttachedToVisualTree() || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                        button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return null;
                    var position = Center(button, window);
                    return window.InputHitTest(position) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)) ? position : null;
                }
                bool Immutable() => before.SequenceEqual(History()) && observer.ReadComposerQueue().Count == 0 &&
                    observer.GetThread(home.ThreadId)?.Turns.Count == 1 && observer.GetThread(target.ThreadId)?.Turns.Count == 16;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            (string Id, string Turn, string User, string Assistant)[] History() =>
                new[] { home.ThreadId, target.ThreadId }.SelectMany(id => store.GetThread(id)!.Turns.Select(turn =>
                    (id, turn.TurnId, turn.UserMessage, turn.AssistantMarkdown))).ToArray();
        }
        finally { fixture.Delete(recursive: true); }
    }
}
