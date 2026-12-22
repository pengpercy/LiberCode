using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeThreadSenderDisclosure()
    {
        // Frozen MessagesTimeline.browser.test.tsx:1220,1261. Exercise the native local
        // sender, unavailable local identity, and an actual search beyond the fold.
        const string message = "Review finished\n\nThe migration needs a backfill.";
        const string needle = "drops the index";
        var report = string.Concat(Enumerable.Repeat("Checked the next file.\n\n", 16)) + "The migration drops the index.";
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("fixture", "Fixture", "Inbox", Selection);
        var source = engine.CreateThread("fixture", "Fixture", "Release lead", Selection);
        var decoy = engine.CreateThread("fixture", "Fixture", source.Title, Selection);
        engine.AppendTurn(owner.ThreadId, "Ordinary user prompt", "", Selection);
        engine.AppendTurn(owner.ThreadId, message, "", Selection,
            execution: new(Selection, null, null, SenderThreadId: source.ThreadId, SenderTitle: source.Title));
        engine.AppendTurn(owner.ThreadId, "Unreachable review", "", Selection,
            execution: new(Selection, null, null, SenderThreadId: "missing-sender", SenderTitle: source.Title));
        engine.AppendTurn(owner.ThreadId, report, "", Selection,
            execution: new(Selection, null, null, SenderThreadId: source.ThreadId, SenderTitle: source.Title));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(owner.ThreadId) };
        foreach (var sender in new[] { decoy, source })
            if (vm.Threads.All(thread => thread.ThreadId != sender.ThreadId)) vm.Threads.Add(sender);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 930, Height = 660, Content = timeline };
        window.Show();
        try
        {
            Pump(260);
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            FindTextBlock? Body(string prompt) => timeline.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(block => block.ChatPlainText == prompt && block.IsEffectivelyVisible);
            Button? OpenSender() => timeline.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "OpenThreadSender" && button.IsEffectivelyVisible);
            ToggleButton? Card(string prompt) => timeline.GetVisualDescendants().OfType<ToggleButton>()
                .SingleOrDefault(button => button.Name == "ThreadSenderDisclosure" && button.IsEffectivelyVisible &&
                    button.DataContext is ChatTurnViewModel row && row.Record.UserMessage == prompt);
            Require(vm.ActiveTurns.Count == 4 && vm.ActiveTurns[1].HasThreadSender && vm.ActiveTurns[3].HasThreadSender,
                "both actual received turns have sender provenance before rendering");
            Require(Card(message) is { IsChecked: false } && Body(message) is null && Body(report) is null && OpenSender() is null,
                "a received message starts as a single disclosure with its body and sender action folded");
            var card = Card(message)!;
            var label = card.GetVisualDescendants().OfType<TextBlock>().Single(text =>
                text.Text?.Contains("Review finished", StringComparison.Ordinal) == true);
            Require(label.TextLayout.TextLines.Count == 1 && label.Text!.Contains(source.Title, StringComparison.Ordinal) &&
                !label.Text.Contains("backfill", StringComparison.Ordinal) && AutomationProperties.GetName(card) == label.Text &&
                Body("Ordinary user prompt") is not null, "the accessible one-line label omits the body and ordinary prompts stay visible");
            var semanticStates = new List<ExpandCollapseState?>();
            semanticStates.Add(ReadDisclosureState(card));
            Click(window, card);
            WaitFor(() => Card(message)?.IsChecked == true && Body(message) is not null && OpenSender() is not null,
                "expanding the native peer card reveals the original body and source action");
            semanticStates.Add(ReadDisclosureState(Card(message)!));
            Click(window, OpenSender()!);
            WaitFor(() => vm.SideThread?.ThreadId == source.ThreadId && vm.ActiveThread?.ThreadId == owner.ThreadId,
                "the exact sender opens in the side pane, not the earlier same-title conversation");
            Click(window, Card(message)!);
            WaitFor(() => Body(message) is null && OpenSender() is null, "the same disclosure closes without navigating");
            semanticStates.Add(ReadDisclosureState(Card(message)!));
            Click(window, Card("Unreachable review")!);
            WaitFor(() => Body("Unreachable review") is not null && OpenSender() is null,
                "a missing local sender is readable but cannot open the same-title decoy");
            vm.OpenThreadFindCommand.Execute(null);
            Pump(160);
            timeline.FindControl<TextBox>("ThreadFindField")!.Text = needle;
            WaitFor(() => vm.ThreadFindCount == "1/1" && Card(report)?.IsChecked == true &&
                Body(report)?.FindQuery == needle && VisibleMatch(), "a real deep Find result expands the peer, highlights it and scrolls it into view");
            semanticStates.Add(ReadDisclosureState(Card(report)!));
            vm.CloseThreadFindCommand.Execute(null);
            WaitFor(() => Card(report)?.IsChecked == false && Body(report) is null && Card("Unreachable review")?.IsChecked == true,
                "closing Find restores only the automatically expanded card");
            Require(vm.ActiveThread?.ThreadId == owner.ThreadId && engine.GetThread(owner.ThreadId)!.Turns.Count == 4 &&
                engine.GetThread(source.ThreadId)!.Turns.Count == 0, "no search, disclosure or side-pane operation sends a message");
            semanticStates.Add(ReadDisclosureState(Card(report)!));
            Require(semanticStates.SequenceEqual(new ExpandCollapseState?[]
                { ExpandCollapseState.Collapsed, ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed,
                  ExpandCollapseState.Expanded, ExpandCollapseState.Collapsed }),
                "native agent disclosure automation old red: exact real folded/expanded/Find lifecycle lacks accessible expansion state");
            var disabledSourceCard = Card("Unreachable review")!;
            var automation = (IExpandCollapseProvider)ControlAutomationPeer.CreatePeerForElement(disabledSourceCard)!;
            Require(!automation.ShowsMenu, "the received message disclosure does not expose a menu");
            automation.Collapse();
            WaitFor(() => Card("Unreachable review")?.IsChecked == false && Body("Unreachable review") is null,
                "the accessibility action collapses the same original view-model binding");
            automation.Expand();
            WaitFor(() => Card("Unreachable review")?.IsChecked == true && Body("Unreachable review") is not null &&
                OpenSender() is null && vm.ActiveThread?.ThreadId == owner.ThreadId &&
                engine.GetThread(owner.ThreadId)!.Turns.Count == 4,
                "the accessibility action expands only the original text and does not open a sender or dispatch");

            static ExpandCollapseState? ReadDisclosureState(ToggleButton button) =>
                (ControlAutomationPeer.CreatePeerForElement(button) as IExpandCollapseProvider)?.ExpandCollapseState;

            bool VisibleMatch()
            {
                if (Body(report) is not { } text || text.FindAncestorOfType<UserMessageFold>() is not { IsExpanded: true } fold)
                    return false;
                var spans = ((int Offset, int Length)[])typeof(FindTextBlock).GetMethod("FindSpans",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(text, [])!;
                if (spans.Length != 1 || spans[0] != (report.IndexOf(needle, StringComparison.Ordinal), needle.Length)) return false;
                var range = text.TextLayout.HitTestTextPosition(spans[0].Offset);
                return range.Height > 0 && range.Top > 176 && range.Bottom <= fold.Bounds.Height + 1 &&
                    text.TranslatePoint(range.Position, scroll) is { } point && point.Y >= 0 &&
                    point.Y + range.Height <= scroll.Bounds.Height;
            }
        }
        finally { window.Close(); }
    }
}
