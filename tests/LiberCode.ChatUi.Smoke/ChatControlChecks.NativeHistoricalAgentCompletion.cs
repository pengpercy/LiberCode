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
    internal static void NativeHistoricalAgentCompletion()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string run = "owned-fixture-run";
        const string separateRun = "independent-fixture-run";
        const string focusTitle = "A claimed review";
        const string siblingTitle = "Its still-running sibling";
        const string otherTitle = "The other run";
        const string peerTitle = "The other parent";
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("native-historical-agent-fixture", "Fixture", "Parent", Selection);
        var peer = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Unrelated parent", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        var coordinator = (DelegationCoordinator)typeof(MainWindowViewModel).GetField("_delegations", hidden)!.GetValue(vm)!;
        var gates = new[] { focusTitle, siblingTitle, otherTitle, peerTitle }.ToDictionary(
            title => title, _ => new TaskCompletionSource<DelegationResult>(TaskCreationOptions.RunContinuationsAsynchronously));
        var queue = (System.Collections.IDictionary)typeof(MainWindowViewModel).GetField("_queues", hidden)!.GetValue(vm)!;
        var liveRuns = (System.Collections.IDictionary)typeof(MainWindowViewModel).GetField("_liveRuns", hidden)!.GetValue(vm)!;
        var wakingParents = (HashSet<string>)typeof(MainWindowViewModel).GetField("_wakingParents", hidden)!.GetValue(vm)!;
        var executed = new HashSet<string>(StringComparer.Ordinal);
        // The production coordinator still creates the child, publishes transitions and settles it.
        // Replace only the external executor: every task is local shared/inert, with no process.
        Func<DelegationExecution, CancellationToken, Task<DelegationResult>> inert = (execution, ct) =>
        {
            Require(executed.Add(execution.Task.TaskId) && !execution.Task.WakeParent &&
                execution.Task.Isolation == DelegationIsolation.Shared, "Only the inert local child executor is entered.");
            coordinator.ReportRunState(execution.Thread.ThreadId, DelegatedTaskState.Running);
            return gates[execution.Task.Title].Task.WaitAsync(ct);
        };
        typeof(DelegationCoordinator).GetField("_run", hidden)!.SetValue(coordinator, inert);
        var target = Start(parent, run, focusTitle);
        var sibling = Start(parent, run, siblingTitle);
        var other = Start(parent, separateRun, otherTitle);
        var peerTask = Start(peer, run, peerTitle); // Repeated run identifier cannot cross root scope.
        var parentTurn = Settle(parent, run, "Parent final answer");
        var otherTurn = Settle(parent, separateRun, "Other final answer");
        var peerTurn = Settle(peer, run, "Peer final answer");
        var parentRecord = Present(parent);
        var peerRecord = Present(peer);
        vm.ActiveThread = peerRecord;

        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Content = timeline, Width = 1000, Height = 1050 };
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => HasStatus(Card(peerTitle), false), "The separate parent's local running card is mounted first.");
            vm.ActiveThread = parentRecord;
            WaitFor(() => HasStatus(Card(focusTitle), false) && HasStatus(Card(siblingTitle), false) &&
                HasStatus(Card(otherTitle), false) && Card(peerTitle) is null,
                "The exact active settled parent mounts its three local running snapshots, excluding the peer.");
            Require(queue.Values.Cast<System.Collections.ICollection>().All(items => items.Count == 0) &&
                liveRuns.Count == 0 && wakingParents.Count == 0, "There is no queued or ongoing provider work in this fixture.");
            var mounted = new[] { Card(focusTitle)!, Card(siblingTitle)!, Card(otherTitle)! };
            var ownedOrder = Snapshot();
            Require(mounted[0].Focus(), "The actual existing child button accepts focus.");
            Pump(100);
            Require(mounted[0].IsFocused && vm.ActiveThread?.ThreadId == parent.ThreadId &&
                vm.ActiveTurns.Any(turn => turn.Record.TurnId == parentTurn.TurnId && !turn.IsLive &&
                    turn.Record.Execution is { Status: ThreadStatus.Completed, ApplicationRunId: run }) &&
                vm.ActiveTurns.Any(turn => turn.Record.TurnId == otherTurn.TurnId) &&
                coordinator.GetTask(target.TaskId) is { IsNative: false, State: DelegatedTaskState.Running } running &&
                running.ParentThreadId == parent.ThreadId && running.ParentRunId == run &&
                running.ChildThreadId == target.ChildThreadId && running.ChildThreadId is not null,
                "Historical agent preflight: an exact already-settled run owns the focused running card.");
            Console.WriteLine("Historical agent preflight: an exact already-settled run owns the focused running card.");

            Complete(peerTask);
            Require(HasStatus(mounted[0], false) && HasStatus(mounted[1], false) &&
                HasStatus(mounted[2], false) && Card(peerTitle) is null && Snapshot().SequenceEqual(ownedOrder),
                "A completed child of the unrelated parent cannot update or replace any current card.");

            Complete(target);
            Require(vm.FinishedAgentRuns.Any(row => row.Task.TaskId == target.TaskId) &&
                coordinator.GetTask(sibling.TaskId)?.State == DelegatedTaskState.Running &&
                coordinator.GetTask(other.TaskId)?.State == DelegatedTaskState.Running,
                "The real action changed the owning task and refreshed Details without settling either neighbor.");
            Require(HasStatus(mounted[0], true),
                "Historical agent red: the already mounted settled parent card shows Completed on the real owned child event.");

            Require(ReferenceEquals(Card(focusTitle), mounted[0]) && mounted[0].IsFocused &&
                HasStatus(mounted[1], false) && HasStatus(mounted[2], false) && Snapshot().SequenceEqual(ownedOrder),
                "Only the label of the original focused button changes; surrounding children and physical order stay intact.");
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == peer.ThreadId);
            WaitFor(() => HasStatus(Card(peerTitle), true) && Card(focusTitle) is null,
                "Revisiting the previously mounted peer shows its own completed child, not a stale cache.");
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == parent.ThreadId);
            WaitFor(() => HasStatus(Card(focusTitle), true) && HasStatus(Card(siblingTitle), false) &&
                HasStatus(Card(otherTitle), false) && Card(peerTitle) is null,
                "Returning to the original parent preserves only its exact completed child status.");
            Require(engine.GetThread(parent.ThreadId)!.Turns.SequenceEqual([parentTurn, otherTurn]) &&
                engine.GetThread(peer.ThreadId)!.Turns.SequenceEqual([peerTurn]) &&
                new[] { target, sibling, other, peerTask }.All(task =>
                    !coordinator.GetTask(task.TaskId)!.WakeParent && engine.GetThread(task.ChildThreadId!)!.Turns.Count == 0) &&
                executed.SetEquals(new[] { target.TaskId, sibling.TaskId, other.TaskId, peerTask.TaskId }) &&
                liveRuns.Count == 0 && wakingParents.Count == 0 &&
                queue.Values.Cast<System.Collections.ICollection>().All(items => items.Count == 0),
                "Exactly four inert executions ran; no real provider, parent resume, queue or conversation work occurred.");
            Console.WriteLine("Historical agent accepted: exact settled card status, original focus and order, and owner-safe history revisit.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        DelegatedTaskRecord Start(ThreadRecord owner, string ownerRun, string title) => coordinator.Start(new(
            owner, ownerRun, AppContext.BaseDirectory, Selection, "Inert fixture text", title, DelegationIsolation.Shared,
            owner.RuntimeMode, owner.InteractionMode, WakeParent: false));

        ChatTurnRecord Settle(ThreadRecord owner, string ownerRun, string answer) => engine.AppendTurn(
            owner.ThreadId, "A saved prompt", answer, Selection,
            execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: ownerRun));

        ThreadRecord Present(ThreadRecord owner)
        {
            var saved = engine.GetThread(owner.ThreadId)!;
            vm.Threads[vm.Threads.ToList().FindIndex(thread => thread.ThreadId == owner.ThreadId)] = saved;
            return saved;
        }

        void Complete(DelegatedTaskRecord task)
        {
            gates[task.Title].SetResult(new(DelegatedTaskState.Completed, "Inert fixture completed."));
            WaitFor(() => coordinator.GetTask(task.TaskId)?.State == DelegatedTaskState.Completed &&
                vm.Threads.Any(row => row.ThreadId == task.ChildThreadId && row.Status == ThreadStatus.Completed),
                "The real coordinator completion and its UI-thread projection both arrived.");
            Pump(100);
        }

        Button? Card(string title) => Snapshot().SingleOrDefault(button =>
            button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == title));

        Button[] Snapshot() => timeline.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("row") &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is focusTitle or siblingTitle or otherTitle or peerTitle))
            .ToArray();

        static bool HasStatus(Button? card, bool completed) => card?.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsEffectivelyVisible && (completed
                ? text.Text is "Completed" or "已完成" : text.Text is "Working" or "运行中")) == true;
    }
}
