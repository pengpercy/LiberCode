using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task MessageActionsTouch()
    {
        const string userText = "Local touch fixture";
        const string replyText = "Offline assistant action";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("touch-fixture", "Fixture", "Narrow action row", Selection);
        engine.AppendTurn(thread.ThreadId, userText, replyText, Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 510, Height = 630, Content = timeline };
        window.Show();
        try
        {
            window.MouseMove(new Point(2, 2));
            Pump(310);
            var rails = timeline.GetVisualDescendants().OfType<StackPanel>()
                .Where(row => row.Classes.Contains("userMessageActions") || row.Classes.Contains("assistantActions")).ToArray();
            Require(rails.Length == 2, "small timeline keeps both real action rails");
            var userRail = rails.Single(x => x.Classes.Contains("userMessageActions"));
            var assistantRail = rails.Single(x => x.Classes.Contains("assistantActions"));
            var userCopy = Copy(userRail);
            var assistantCopy = Copy(assistantRail);
            var userSlot = userRail.Bounds;
            var assistantSlot = assistantRail.Bounds;
            Require(rails.All(row => row.Opacity < .05 && !row.IsHitTestVisible),
                "mouse rest reserves geometry without an invisible pointer action");
            var board = window.Clipboard ?? throw new InvalidOperationException("Missing fixture clipboard.");
            await board.SetTextAsync("click sentinel");

            // The first contact falls exactly on a previously concealed copy
            // target. It opts this timeline into touch mode, not into copy.
            Tap(userCopy);
            Pump(320);
            Require(await board.TryGetTextAsync() == "click sentinel", "first contact reveals rather than invoking invisible copy");
            Require(timeline.Classes.Contains("touchMessageActions") && rails.All(row => row.Opacity > .95 && row.IsHitTestVisible),
                "actual touch exposes both local action lines without mouse hover");
            Require(userRail.Bounds == userSlot && assistantRail.Bounds == assistantSlot,
                "coarse and narrow action modes do not move or resize the reserved rail");
            Tap(userCopy);
            Pump(125);
            Require(await board.TryGetTextAsync() == userText, "intentional second touch invokes the user copy button");
            Tap(assistantCopy);
            Pump(125);
            Require(await board.TryGetTextAsync() == replyText, "assistant action is independently touch accessible");

            window.MouseMove(Center(userCopy, window));
            Pump(275);
            Require(!timeline.Classes.Contains("touchMessageActions"), "a real mouse can return this timeline to hover presentation");
            await board.SetTextAsync("keyboard sentinel");
            Require(assistantCopy.Focus(NavigationMethod.Tab), "assistant action remains keyboard focusable without persistent touch mode");
            Pump(270);
            Require(assistantRail.Opacity > .95 && await board.TryGetTextAsync() == "keyboard sentinel",
                "focus reveals the assistant rail without activating a button");
            Require(userRail.Bounds == userSlot && assistantRail.Bounds == assistantSlot, "keyboard focus does not shift either line");
            Console.WriteLine("Message actions: narrow geometry stable / actual touch fallback / no first-contact activation / exact user and assistant copy / keyboard focus");
        }
        finally { window.Close(); }

        static Button Copy(StackPanel rail) => rail.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Content is SymbolIcon { IconKey: "CopyMessageIcon" });

        void Tap(Button button)
        {
            var point = Center(button, window);
            using var touch = window.TouchBegin(point, RawInputModifiers.None);
            window.TouchEnd(touch, point, RawInputModifiers.None);
        }
    }
}
