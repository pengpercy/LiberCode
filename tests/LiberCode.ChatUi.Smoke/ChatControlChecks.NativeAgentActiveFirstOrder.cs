using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAgentActiveFirstOrder()
    {
        // Frozen mobile-nitro threadAgentsPresentation.test.ts:17, case 195ec82c458f91ae.
        // Native Starting is the pending active state; the desktop uses two
        // existing lists, with previous agents behind a separate disclosure.
        // Seed the existing inert coordinator fixture, never start/stop a task.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("agent-order-fixture", "Fixture", "Parent", Selection);
        var peer = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Other parent", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = parent };
        var coordinator = (DelegationCoordinator)typeof(MainWindowViewModel).GetField("_delegations", hidden)!.GetValue(vm)!;
        var tasks = (Dictionary<string, DelegatedTaskRecord>)typeof(DelegationCoordinator).GetField("_tasks", hidden)!
            .GetValue(coordinator)!;
        var refresh = typeof(MainWindowViewModel).GetMethod("RefreshAgentRuns", hidden)!;
        var date = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        var done1 = TaskRecord("done-1", parent, DelegatedTaskState.Completed, 0);
        var run1 = TaskRecord("run-1", parent, DelegatedTaskState.Running, 1);
        var fail1 = TaskRecord("fail-1", parent, DelegatedTaskState.Failed, 2);
        var wait1 = TaskRecord("wait-1", parent, DelegatedTaskState.Waiting, 3);
        var pend1 = TaskRecord("pend-1", parent, DelegatedTaskState.Starting, 4);
        var done2 = TaskRecord("done-2", parent, DelegatedTaskState.Completed, 5);
        var foreign = TaskRecord("foreign", peer, DelegatedTaskState.Running, 6);
        // Deliberately seed out of insertion order. The real coordinator's
        // stable creation order gives the exact interleaved frozen six rows.
        DelegatedTaskRecord[] all = [fail1, foreign, done2, wait1, done1, pend1, run1];
        foreach (var task in all) tasks.Add(task.TaskId, task);
        Require(coordinator.ListByParent(parent.ThreadId).SequenceEqual([done1, run1, fail1, wait1, pend1, done2]),
            "the actual current-parent coordinator yields the frozen interleaved six rows");
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Content = details, Width = 650, Height = 950 };
        window.Show(); window.Activate();
        try
        {
            Refresh();
            var active = details.FindControl<ScrollViewer>("ActiveAgentList")!;
            var history = details.FindControl<ScrollViewer>("PreviousAgentList")!;
            var disclosure = details.FindControl<ToggleButton>("PreviousAgentsDisclosure")!;
            Require(active.IsEffectivelyVisible && disclosure.IsEffectivelyVisible && disclosure.IsEnabled &&
                disclosure.IsChecked != true && !vm.IsPreviousAgentsOpen &&
                vm.ActiveAgentRuns.Select(row => row.Task).SequenceEqual([run1, wait1, pend1]) &&
                vm.FinishedAgentRuns.Select(row => row.Task).SequenceEqual([done1, fail1, done2]) &&
                vm.PreviousAgentCount == 3 && Rows(active).Select(RowTask).SequenceEqual([run1, wait1, pend1]) &&
                Stable(), "exact native active/finished grouping before opening the previous disclosure");
            RequireRows(active, [run1, wait1, pend1]);
            Click(window, disclosure);
            WaitFor(() => vm.IsPreviousAgentsOpen && disclosure.IsChecked == true && history.IsEffectivelyVisible &&
                Rows(history).Length == 3, "physical previous-agent disclosure opens the exact real terminal list");
            Pump(250);
            RequireRows(active, [run1, wait1, pend1]);
            RequireRows(history, [done1, fail1, done2]);
            var visible = Rows(active).Concat(Rows(history)).ToArray();
            Require(visible.Select(RowTask).SequenceEqual([run1, wait1, pend1, done1, fail1, done2]) &&
                visible.Select(Top).Zip(visible.Select(Top).Skip(1), (a, b) => a < b).All(ordered => ordered) &&
                visible.Take(3).All(button => ((AgentRunRow)button.DataContext!).CanStop) &&
                visible.Skip(3).All(button => !((AgentRunRow)button.DataContext!).CanStop) && Stable(),
                "native mounted active-first vertical order preserves both frozen relative groups, distinct exact row identities and no dispatch");
            Console.WriteLine("Native agent active-first order: exact mounted run-1, wait-1, pend-1, done-1, fail-1, done-2 with stable relative order and physical disclosure.");

            Click(window, disclosure);
            WaitFor(() => !vm.IsPreviousAgentsOpen && disclosure.IsChecked != true && !history.IsEffectivelyVisible,
                "physical previous-agent disclosure closes without changing active order");
            RequireRows(active, [run1, wait1, pend1]);
            vm.ActiveThread = peer;
            Refresh();
            RequireRows(active, [foreign]);
            Require(!disclosure.IsEffectivelyVisible && vm.PreviousAgentCount == 0 && Stable(),
                "other-parent route only displays its own child and no previous list");
            vm.ActiveThread = parent;
            Refresh();
            RequireRows(active, [run1, wait1, pend1]);
            Require(disclosure.IsEffectivelyVisible && Stable(), "return to original parent preserves the exact roster and no task mutation");
            Console.WriteLine("Native agent active-first order isolation: physical close and parent round-trip preserve the exact roster; no provider or task action.");
        }
        finally { window.Close(); }

        void Refresh() { refresh.Invoke(vm, [false]); Pump(250); }
        AgentRunButton[] Rows(Control root) => root.GetVisualDescendants().OfType<AgentRunButton>()
            .Where(button => button.IsEffectivelyVisible && button.DataContext is AgentRunRow).ToArray();
        static DelegatedTaskRecord RowTask(AgentRunButton button) => ((AgentRunRow)button.DataContext!).Task;
        double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
        void RequireRows(Control root, DelegatedTaskRecord[] expected)
        {
            var rows = Rows(root);
            Require(rows.Select(RowTask).SequenceEqual(expected) && rows.Select(Top).Zip(rows.Select(Top).Skip(1),
                (a, b) => a < b).All(ordered => ordered) && rows.All(button =>
                    button.IsAttachedToVisualTree() && button.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.IsEffectivelyVisible && text.Text == RowTask(button).Title)),
                "actual mounted native agent rows have exact titles, state identity and relative Y order");
        }
        bool Stable() => tasks.Count == all.Length && all.All(task => ReferenceEquals(tasks[task.TaskId], task)) &&
            engine.GetThread(parent.ThreadId)!.Turns.Count == 0 && engine.GetThread(peer.ThreadId)!.Turns.Count == 0;
        DelegatedTaskRecord TaskRecord(string id, ThreadRecord owner, DelegatedTaskState state, int seconds) =>
            new(id, owner.ThreadId, null, id, Selection, DelegationIsolation.Shared, null, state, null,
                date.AddSeconds(seconds), state is DelegatedTaskState.Completed or DelegatedTaskState.Failed ? date.AddSeconds(seconds + 10) : null,
                ParentRunId: "synthetic-" + owner.ThreadId);
    }
}
