using Avalonia;
using Avalonia.Controls;
using System.Reflection;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PlanFind()
    {
        const string hidden = "exact hidden proposal needle";
        const string heading = "Provider proposal heading";
        var contents = "# " + heading + "\r\r## Summary\r\r" +
            string.Join('\r', Enumerable.Range(1, 24).Select(i => $"Short plan item {i}").Append(hidden));
        var plan = new ProviderTurnPlan(ProviderTurnPlanKind.Proposal, "offline-plan-find", "", [], contents);
        var activities = new List<TurnActivityItem>();
        Require(ProviderTurnPlanProjection.Apply(activities, plan, Time), "fixture creates a genuine proposal");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-project", "Fixture", "Plan Find", Selection);
        for (var i = 0; i < 5; i++) engine.AppendTurn(thread.ThreadId, $"Prior {i}",
            string.Join('\n', Enumerable.Range(1, 5).Select(line => $"Earlier reply {i}, line {line}")), Selection);
        engine.AppendTurn(thread.ThreadId, "Produce a plan", "Fixture summary", Selection, activities, workLog: MakeWork(0));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 940, Height = 690, Content = timeline };
        window.Show();
        try
        {
            Pump(260);
            if (!vm.ActiveTurns[^1].ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), settleMs: 400);
            WaitFor(() => ProposalText() is { }, "proposal becomes visible inside the opened work log");
            Require(ProposalText()?.Text is { } preview && !preview.Contains(hidden, StringComparison.Ordinal),
                "CR-only plan begins collapsed without its hidden tail");

            vm.OpenThreadFindCommand.Execute(null);
            Pump(180);
            timeline.FindControl<TextBox>("ThreadFindField")!.Text = heading;
            WaitFor(() => vm.ActiveThreadFindHit is { IsPlanTitle: true } &&
                ProposalCard()?.FindControl<FindTextBlock>("ProposalTitle")?.FindQuery == heading &&
                ProposalText()?.Text?.Contains(hidden, StringComparison.Ordinal) == false,
                "Find reaches the exact visible plan heading without expanding the body");
            Require(vm.ThreadFindCount == "1/1", "the heading appears only once in Find");
            timeline.FindControl<TextBox>("ThreadFindField")!.Text = hidden;
            WaitFor(() => vm.HasThreadFindMatches && ProposalText()?.Text?.Contains(hidden, StringComparison.Ordinal) == true,
                "Find reveals the exact hidden proposal match");
            Require(vm.ThreadFindCount == "1/1", "one visible target for the hidden proposal match");
            vm.CloseThreadFindCommand.Execute(null);
            WaitFor(() => ProposalText()?.Text is { } collapsed && !collapsed.Contains(hidden, StringComparison.Ordinal),
                "clearing Find restores the proposal's manual collapsed state");
            var scroll = timeline.FindControl<ScrollViewer>("MessageScroll")!;
            // Use the real timeline action: a direct ScrollViewer setter can
            // race the final virtualized layout pass after closing Find.
            if (timeline.FindControl<Border>("ScrollLatest") is { IsEffectivelyVisible: true, Child: Button latest })
                Click(window, latest);
            else
                scroll.ScrollToEnd();
            WaitFor(() => scroll.ScrollBarMaximum.Y > 0 &&
                Math.Abs(scroll.Offset.Y - scroll.ScrollBarMaximum.Y) <= 2,
                "the native timeline establishes a true scrolling tail after closing Find");
            var before = ProposalCard()!;
            var top = before.TranslatePoint(default, scroll)!.Value.Y;
            var oldBottom = scroll.ScrollBarMaximum.Y;
            Require(oldBottom > 0 && Math.Abs(scroll.Offset.Y - oldBottom) <= 2, "manual plan fixture starts at a real scrolling tail");
            var button = before.FindControl<Button>("PlanDisclosureButton")!;
            var queuedSettlement = new List<Action>();
            var scheduleProperty = typeof(MessagesTimeline).GetProperty("ScheduleWorkDisclosureAnchor",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            scheduleProperty.SetValue(timeline, (Func<Action, TimeSpan, IDisposable>)((action, _) =>
            {
                queuedSettlement.Add(action);
                return new FixtureSettlementLease(() => queuedSettlement.Remove(action));
            }));
            var collapsedHeight = before.Bounds.Height;
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled,
                "the real plan disclosure action is available");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(queuedSettlement.Count == 1,
                $"the real disclosure creates one pending settlement callback, saw {queuedSettlement.Count}");
            Require(ReferenceEquals(ProposalCard(), before) && Math.Abs(before.Bounds.Height - collapsedHeight) <= 0.5,
                $"the first settlement can arrive before the expanded arrangement ({collapsedHeight} → {before.Bounds.Height})");
            Require(oldBottom > 48, "the fixture has enough actual extent for an offset adjustment");

            // Model the settlement callback arriving before the expanded card is laid out.
            // A pending presenter update can then publish an old, passive offset.
            var firstSettlement = queuedSettlement[0];
            queuedSettlement.RemoveAt(0);
            firstSettlement();
            scroll.Offset = new Vector(scroll.Offset.X, oldBottom - 48);
            for (var frame = 0; frame < 16; frame++)
            {
                Pump(20);
                var after = ProposalCard();
                Require(after is not null, "exact plan remains realized during manual disclosure");
                Near(after!.TranslatePoint(default, scroll)!.Value.Y, top, "plan card top stays pinned, not its moving bottom button");
            }
            Require(ProposalText()?.Text?.Contains(hidden, StringComparison.Ordinal) == true,
                $"manual expansion reveals the hidden tail (height {ProposalCard()?.Bounds.Height}, scroll end {oldBottom}→{scroll.ScrollBarMaximum.Y})");
            WaitFor(() => scroll.ScrollBarMaximum.Y > oldBottom,
                $"the real expanded measure grows the timeline downward from {oldBottom}");
            Near(ProposalCard()!.TranslatePoint(default, scroll)!.Value.Y, top,
                "the final expanded layout still pins the exact card top");
            Require(engine.GetThread(thread.ThreadId)?.Turns.Count == 6 && plan.ProposedMarkdown == contents && vm.ComposerText.Length == 0,
                "finding and expanding a proposal cannot send, rewrite its text, or prepare a draft");
        }
        finally { window.Close(); }
        Console.WriteLine("Plan Find: collapsed CR plan / hidden match reveal / restore on close / card anchored during manual expansion");

        ProviderTurnPlanView? ProposalCard() => timeline.GetVisualDescendants().OfType<ProviderTurnPlanView>()
            .SingleOrDefault(card => card.IsEffectivelyVisible && card.DataContext is ProviderTurnPlan p && p.ItemId == plan.ItemId);
        FindTextBlock? ProposalText() => ProposalCard()?.FindControl<FindTextBlock>("SearchPlanProposal");
    }

    private sealed class FixtureSettlementLease(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}
