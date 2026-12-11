using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static readonly ModelSelection Selection = new("fixture", ProviderDriverKind.Codex, "offline", "default");
    private const string Time = "2026-12-05T00:00:00Z";

    internal static async Task SentMessageActions()
    {
        MessageTimestampPresentation();
        T3InertUserHtmlTimeline();
        const string stored = "/review exact  &  text\r\n\r\n  second line \t\r\n \t";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Clipboard", Selection);
        var sent = engine.AppendTurn(thread.ThreadId, stored, "Fixture reply", Selection,
            execution: new(Selection, null, null, UserMessageAt: DateTimeOffset.Parse(Time, System.Globalization.CultureInfo.InvariantCulture)));
        var attached = engine.AppendTurn(thread.ThreadId, "", "", Selection,
            attachments: [new MessageAttachment("fixture.txt", "text/plain", "")]);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm, Focusable = true };
        var window = new Window { Width = 1000, Height = 640, Content = timeline };
        window.Show();
        try
        {
            Pump(320);
            var groups = timeline.GetVisualDescendants().OfType<StackPanel>().Where(x => x.Classes.Contains("userMessageGroup")).ToArray();
            var group = groups.Single(x => x.DataContext is ChatTurnViewModel turn && turn.Record == sent);
            var attachedGroup = groups.Single(x => x.DataContext is ChatTurnViewModel turn && turn.Record == attached);
            Require(attachedGroup.IsEffectivelyVisible &&
                attachedGroup.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible && x.Classes.Contains("sentAttachment")) &&
                attachedGroup.GetVisualDescendants().OfType<UserMessageFold>().Single().IsEffectivelyVisible == false,
                "attachment-only submissions render their attachment without an empty prompt row");
            Require(!groups.SelectMany(x => x.GetVisualDescendants()).OfType<TextBlock>()
                .Any(x => x.Name == "UserDeliveryStatus" && x.IsEffectivelyVisible), "settled rows do not reserve a blank delivery label");
            var rail = group.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Classes.Contains("userMessageActions"));
            var bubble = group.GetVisualDescendants().OfType<Border>().Single(x => x.Name == "SearchUserMessage");
            var display = group.GetVisualDescendants().OfType<FindTextBlock>().Single(x => x.Text?.StartsWith("/review", StringComparison.Ordinal) == true);
            Require(display.Text == "/review exact  &  text\r\n\r\n  second line \t", "keep internal line breaks and remove only trailing display rows");
            Require(!timeline.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text is "今天" or "Today"), "no fixed Today label");
            Require(rail.Opacity < 0.05, "resting actions are visually concealed");
            var timestamp = rail.GetVisualDescendants().OfType<TextBlock>().Single();
            Require(!string.IsNullOrWhiteSpace(timestamp.Text) && timestamp.Text == vm.ActiveTurns[0].UserMessageTimestamp, "send time displayed");

            window.MouseMove(Center(bubble, window));
            Pump(350);
            Require(group.IsPointerOver && rail.Opacity > 0.95, "pointer hover reveals message actions");
            var buttons = rail.GetVisualDescendants().OfType<Button>().ToArray();
            var copy = buttons.Single(x => x.Content is SymbolIcon { IconKey: "CopyMessageIcon" });
            var link = buttons.Single(x => x.Content is SymbolIcon { IconKey: "LinkIcon" });
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
            await clipboard.SetTextAsync("before copy");
            Click(window, copy);
            Require(await clipboard.TryGetTextAsync() == stored, "clipboard holds the exact original prompt, not bubble presentation");
            await clipboard.SetTextAsync("copy repeat sentinel");
            Click(window, copy);
            Require(await clipboard.TryGetTextAsync() == "copy repeat sentinel" && copy.Content is SymbolIcon { IconKey: "CheckIcon" },
                "copied checkmark suppresses another write without removing keyboard focus");
            Click(window, link);
            var url = await clipboard.TryGetTextAsync();
            Require(url is not null && Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
                parsed.Host == "app.t3.codes" && parsed.AbsolutePath == "/new" &&
                PromptSharePreviewParser.Parse(url).Preview?.Body == stored.Trim().Replace("\r\n", "\n"),
                "clipboard holds a reusable prompt-only link");
            await clipboard.SetTextAsync("link repeat sentinel");
            Click(window, link);
            Require(await clipboard.TryGetTextAsync() == "link repeat sentinel" && link.Content is SymbolIcon { IconKey: "CheckIcon" },
                "link checkmark suppresses another clipboard write");
            Require(vm.ActiveTurns.Count == 2 && vm.ActiveTurns[0].Record.UserMessage == stored,
                "copying must not mutate the stored prompt or submit another turn");

            // Pointer clicks may retain focus; leave both hover and focus before checking idle.
            Require(timeline.Focus(NavigationMethod.Tab), "can leave the message action rail");
            window.MouseMove(new Point(1, 1));
            Pump(340);
            Require(rail.Opacity < 0.05, "leaving the user message restores resting opacity");
            Require(copy.Focus(NavigationMethod.Tab), "send actions are keyboard focusable");
            Pump(340);
            Require(copy.IsFocused && rail.Opacity > 0.95, "keyboard focus reveals the same actions");
        }
        finally { window.Close(); }
        Console.WriteLine("Sent message: hover / focus / plain copy / prompt link / copy cooldown / exact stored text");
    }

    internal static void WorkDisclosure()
    {
        var terminal = new ChatTurnViewModel(new ChatTurnRecord("offline-work", "Prompt", "Answer", "Codex", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null), WorkLog: MakeWork(3)));
        var log = new TurnWorkLogView { DataContext = terminal };
        var followingReply = new TextBlock { Text = "Following reply" };
        var layout = new StackPanel { Spacing = 10, Children = { log, followingReply } };
        var window = new Window { Width = 600, Height = 470, Content = layout };
        window.Show();
        try
        {
            Pump(240);
            var heading = log.FindControl<Button>("TurnWorkHeader")!;
            var separator = log.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("rule") && x.IsEffectivelyVisible);
            var duration = heading.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Classes.Contains("workDuration"));
            var presenter = heading.GetVisualDescendants().OfType<ContentPresenter>().First();
            var idleInk = duration.Foreground;
            Require(!terminal.ShowWorkDetails && !terminal.ShowTerminalStatus, "collapsed success does not reserve a status line");
            var y = heading.TranslatePoint(default, log)!.Value.Y;
            var separatorY = separator.TranslatePoint(default, log)!.Value.Y;
            Near(log.Bounds.Height, separatorY + separator.Bounds.Height, "no empty space after a collapsed separator");
            var replyY = followingReply.TranslatePoint(default, layout)!.Value.Y;
            Near(replyY - log.Bounds.Height, 10, "collapsed work consumes only the existing timeline spacing");
            Require(Transparent(presenter.Background), "resting duration background is transparent");

            var point = Center(heading, window);
            window.MouseMove(point);
            Pump(80);
            Require(heading.IsPointerOver && !Equals(idleInk, duration.Foreground) && Transparent(presenter.Background),
                "hover increases text contrast without a background fill");
            window.MouseDown(point, MouseButton.Left);
            Pump(60);
            Require(heading.Classes.Contains(":pressed") && Transparent(presenter.Background),
                "pointer down does not fill the duration background");
            window.MouseUp(point, MouseButton.Left);
            Pump(285);
            Require(terminal.ShowWorkDetails && log.Bounds.Height > separatorY + 30, "pointer up opens details below the separator");
            Near(heading.TranslatePoint(default, log)!.Value.Y, y, "header holds its position during disclosure");
            Require(followingReply.TranslatePoint(default, layout)!.Value.Y > replyY, "details move the following reply down");
            terminal.IsLive = true;
            Pump(80);
            var liveStatus = log.FindControl<Grid>("LiveWorkStatusRow")!;
            Require(!liveStatus.IsEffectivelyVisible, "an unconfigured live label does not reserve an empty row");
            typeof(ChatTurnViewModel).GetMethod("ConfigureLiveActivity",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(terminal, ["Fixture Provider"]);
            typeof(ChatTurnViewModel).GetMethod("ApplyLiveStartupPhase",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(terminal, ["starting"]);
            Pump(80);
            Require(liveStatus.IsEffectivelyVisible &&
                liveStatus.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Fixture Provider", StringComparison.Ordinal) == true),
                "real startup label reveals the second row with the provider name");
        }
        finally { window.Close(); }

        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Pinned tail", Selection);
        for (var i = 0; i < 5; i++)
            engine.AppendTurn(thread.ThreadId, $"Prior request {i}", $"Prior reply {i}", Selection);
        engine.AppendTurn(thread.ThreadId, "Latest request", "Latest reply", Selection, workLog: MakeWork(16));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var timelineWindow = new Window { Content = timeline, Width = 650, Height = 350 };
        timelineWindow.Show();
        try
        {
            Pump(300);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            scroll.ScrollToEnd();
            Pump(300);
            var oldBottom = scroll.ScrollBarMaximum.Y;
            Require(oldBottom > 0 && Math.Abs(scroll.Offset.Y - oldBottom) <= 2, "long history starts at a real scrolling tail");
            var header = VisibleWorkHeader(timeline);
            var oldY = header.TranslatePoint(default, scroll)!.Value.Y;
            Click(timelineWindow, header, settleMs: 0);
            for (var frame = 0; frame < 24; frame++)
            {
                Pump(20);
                Near(VisibleWorkHeader(timeline).TranslatePoint(default, scroll)!.Value.Y, oldY, "clicked row is anchored during reflow");
            }
            Require(scroll.ScrollBarMaximum.Y > oldBottom + 50, "disclosure grows the timeline rather than jumping to its new end");

            var expandedHeader = VisibleWorkHeader(timeline);
            var wheelPoint = Center(expandedHeader, timelineWindow);
            Click(timelineWindow, expandedHeader, settleMs: 0);
            // Collapse can re-estimate the virtual extent and move its offset.
            // Measure the real wheel gesture from the position it actually receives.
            var beforeWheel = scroll.Offset.Y;
            Require(beforeWheel > 100, "the viewport can move up without hitting the start");
            timelineWindow.MouseWheel(wheelPoint, new Vector(0, 2), default);
            Pump(320);
            Require(scroll.ScrollBarMaximum.Y >= beforeWheel - 1 && scroll.Offset.Y < beforeWheel - 50,
                "wheel input moves the viewport after a disclosure click, not merely by clamping the collapsed extent");
        }
        finally { timelineWindow.Close(); }
        Console.WriteLine("Work row: no empty status space / hover / press / downward expansion / anchored virtual timeline");
    }

    private static TurnWorkLog MakeWork(int count) => new(Time, 1750,
        Enumerable.Range(0, count).Select(i => new TurnProgressMessage(0, $"Visible detail {i}", Time)).ToArray(), "Answer");

    private static Button VisibleWorkHeader(MessagesTimeline timeline) => timeline.GetVisualDescendants().OfType<Button>()
        .Single(x => x.Name == "TurnWorkHeader" && x.IsEffectivelyVisible);

    private static bool Transparent(IBrush? brush) => brush is null or ISolidColorBrush { Color.A: 0 };
    private static Point Center(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("Unrealized pointer target.");

    private static void Click(Window window, Button button, int settleMs = 110)
    {
        var point = Center(button, window);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        if (settleMs > 0) Pump(settleMs);
    }

    private static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < milliseconds)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(8);
        }
    }

    private static void Near(double actual, double expected, string description) =>
        Require(Math.Abs(actual - expected) <= 2, $"{description}: expected {expected}, saw {actual}");

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
    }
}
