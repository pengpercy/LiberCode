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
    internal static void PlanAnchorBudget()
    {
        ExercisePlanAnchorBudget(changeOwner: false);
        ExercisePlanAnchorBudget(changeOwner: true);
        Console.WriteLine("Plan anchor budget: retries while owned; old callback cannot move the next conversation.");
    }

    private static void ExercisePlanAnchorBudget(bool changeOwner)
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
        var peer = engine.CreateThread("fixture-project", "Fixture", "Unrelated", Selection);
        engine.AppendTurn(peer.ThreadId, "Unrelated question", "Unrelated response", Selection);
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
                return new PlanBudgetSettlementLease(() => queuedSettlement.Remove(action));
            }));
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            var resets = new Queue<Action>();
            var resetSchedule = typeof(MessagesTimeline).GetProperty("SchedulePassiveOffsetBudgetReset", priv)!;
            var budget = typeof(MessagesTimeline).GetField("_passiveOffsetsInFrame", priv)!;
            var owner = typeof(MessagesTimeline).GetField("_workDisclosureAnchor", priv)!;
            var debit = typeof(MessagesTimeline).GetMethod("ApplyPassiveOffset", priv)!;
            var recalculate = typeof(MessagesTimeline).GetMethod("KeepWorkDisclosureHeader", priv)!;
            WaitFor(() => (int)budget.GetValue(timeline)! == 0, "no old viewport frame budget left");
            resetSchedule.SetValue(timeline, (Action<Action>)resets.Enqueue);
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "actual native disclosure exists");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(queuedSettlement.Count == 1 && owner.GetValue(timeline) is not null,
                "real disclosure created the plan anchor before expanded arrangement");
            var early = queuedSettlement[0];
            queuedSettlement.RemoveAt(0);
            early();
            Require(oldBottom > 48, "fixture has real extent for a passive offset");

            // Run real passive writes without letting any other dispatcher job execute.
            for (var i = 1; i <= 3; i++)
            {
                var offset = oldBottom - 4 * i;
                object?[] args = debit.GetParameters().Length == 1 ? [offset] : [offset, null];
                debit.Invoke(timeline, args);
                Near(scroll.Offset.Y, offset, "each passive write reaches the same-frame budget");
            }
            Require((int)budget.GetValue(timeline)! == 3 && resets.Count == 1,
                "three actual writes saturated the cap and queued precisely one reset");
            scroll.Offset = new Vector(scroll.Offset.X, oldBottom - 48);
            recalculate.Invoke(timeline, null);
            var anchor = owner.GetValue(timeline)!;
            var desired = (double)anchor.GetType().GetProperty("RepairedOffset")!.GetValue(anchor)!;
            Require(desired >= 0 && desired <= scroll.ScrollBarMaximum.Y && Math.Abs(desired - scroll.Offset.Y) > 2,
                "the actual card requests an in-range correction still blocked by the cap");
            var reset = resets.Dequeue();

            if (changeOwner)
            {
                vm.ActiveThread = engine.GetThread(peer.ThreadId);
                WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && owner.GetValue(timeline) is null &&
                    ProposalCard() is null, "a real different conversation now owns the native viewport");
                var offset = scroll.Offset;
                reset();
                Require(scroll.Offset == offset && owner.GetValue(timeline) is null &&
                    vm.ActiveThread?.ThreadId == peer.ThreadId, "old reset cannot move the later conversation");
            }
            else
            {
                // Deliver ONLY the scheduled reset; independent layout or Finish cannot rescue it.
                reset();
                Near(scroll.Offset.Y, desired, "W1030 red: the saturated plan anchor must retry when its budget resets");
                // Let subsequent actual layout use the usual background scheduler.
                resetSchedule.SetValue(timeline, (Action<Action>)(callback =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(callback, Avalonia.Threading.DispatcherPriority.Background)));
                while (resets.TryDequeue(out var callback))
                    Avalonia.Threading.Dispatcher.UIThread.Post(callback, Avalonia.Threading.DispatcherPriority.Background);
                for (var frame = 0; frame < 6; frame++)
                {
                    Pump(20);
                    var card = ProposalCard();
                    Require(card is not null, "exact card remains realized during manual expansion");
                    Near(card!.TranslatePoint(default, scroll)!.Value.Y, top, "actual rendered card stays within two units");
                }
                Require(ProposalText()?.Text?.Contains(hidden, StringComparison.Ordinal) == true &&
                    scroll.ScrollBarMaximum.Y > oldBottom, "plan expands and grows the actual timeline");
            }
            Require(engine.GetThread(thread.ThreadId)?.Turns.Count == 6 &&
                engine.GetThread(peer.ThreadId)?.Turns.Count == 1 && plan.ProposedMarkdown == contents && vm.ComposerText.Length == 0,
                "viewport repair cannot send, write the proposal or alter either conversation");
        }
        finally { window.Close(); }

        ProviderTurnPlanView? ProposalCard() => timeline.GetVisualDescendants().OfType<ProviderTurnPlanView>()
            .SingleOrDefault(card => card.IsEffectivelyVisible && card.DataContext is ProviderTurnPlan p && p.ItemId == plan.ItemId);
        FindTextBlock? ProposalText() => ProposalCard()?.FindControl<FindTextBlock>("SearchPlanProposal");
    }

    private sealed class PlanBudgetSettlementLease(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }
}
