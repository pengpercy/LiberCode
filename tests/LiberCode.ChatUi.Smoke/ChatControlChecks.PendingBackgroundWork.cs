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
    internal static void PendingBackgroundWork()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("pending-fixture", "Pending Fixture", "Fixture parent", Selection);
        var child = engine.CreateThread(parent.ProjectId, parent.ProjectName, "App-owned fixture", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = parent };
        T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, hidden)!.GetValue(owner)!;
        var coordinator = Field<DelegationCoordinator>(vm, "_delegations");
        var tasks = Field<Dictionary<string, DelegatedTaskRecord>>(coordinator, "_tasks");
        var live = Field<Dictionary<string, CancellationTokenSource>>(vm, "_liveRuns");
        var turnModels = Field<Dictionary<string, ChatTurnViewModel>>(vm, "_turnModels");
        using var run = new CancellationTokenSource();
        live[parent.ThreadId] = run;
        var now = DateTimeOffset.UtcNow;
        var turn = new ChatTurnRecord("fixture-owned-turn", "", "", Selection.Driver.ToString(), Selection.ModelId,
            "", "", [], [], Execution: new(Selection, null, null));
        turnModels[turn.TurnId] = new ChatTurnViewModel(turn) { IsLive = true };
        var index = vm.Threads.ToList().FindIndex(row => row.ThreadId == parent.ThreadId);
        vm.Threads[index] = parent with { Status = ThreadStatus.Running, Turns = [turn] };
        vm.ActiveThread = vm.Threads[index];
        var current = Native("owned", "Exact native fixture", turn.TurnId);
        var starting = Native("starting", "Exact starting fixture", turn.TurnId) with { State = DelegatedTaskState.Starting };
        var prior = Native("prior", "Prior native fixture", "fixture-prior");
        var foreign = Native("foreign", "Foreign native fixture", turn.TurnId) with
        {
            Selection = Selection with { InstanceId = "foreign-instance" }
        };
        var completed = Native("completed", "Settled native fixture", turn.TurnId) with
        {
            State = DelegatedTaskState.Completed, CompletedAt = now
        };
        var delegated = new DelegatedTaskRecord("app-owned", parent.ThreadId, child.ThreadId, "App-owned fixture", Selection,
            DelegationIsolation.Shared, null, DelegatedTaskState.Waiting, null, now, null, ParentRunId: "previous-app-turn");
        foreach (var task in new[] { current, starting, prior, foreign, completed, delegated })
            tasks.Add(task.TaskId, task);

        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 590, Height = 730, Content = details };
        window.Show();
        try
        {
            Refresh();
            var list = details.FindControl<ScrollViewer>("ActiveAgentList")!;
            Require(list.IsEffectivelyVisible && RuntimeRows().SetEquals([current.Title, starting.Title, delegated.Title]),
                "actual active agent list includes only current native activity and retained app-owned children");
            Require(vm.FinishedAgentRuns.Any(row => row.Task.TaskId == completed.TaskId) &&
                vm.ActiveAgentRuns.All(row => row.Task.TaskId != completed.TaskId),
                "settled native child remains in history without holding an active row");
            tasks[current.TaskId] = current with { State = DelegatedTaskState.Cancelled, CompletedAt = now };
            Refresh();
            Require(RuntimeRows().SetEquals([starting.Title, delegated.Title]) &&
                vm.FinishedAgentRuns.Single(row => row.Task.TaskId == current.TaskId).Task.State == DelegatedTaskState.Cancelled,
                "cancellation retires exactly the intended native child");
            live.Remove(parent.ThreadId);
            Refresh();
            Require(RuntimeRows().SetEquals([delegated.Title]) &&
                engine.GetThread(parent.ThreadId)!.Turns.Count == 0 && engine.GetThread(child.ThreadId)!.Turns.Count == 0,
                "losing live ownership hides native work without mutating child history or dispatching");

            HashSet<string> RuntimeRows() =>
                list.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible &&
                    text.Text?.EndsWith("fixture", StringComparison.Ordinal) == true)
                    .Select(text => text.Text!).ToHashSet(StringComparer.Ordinal);
        }
        finally { window.Close(); }
        Console.WriteLine("Pending background work: exact current native owner, terminal history, unrelated app-owned lifetime, no dispatch.");

        void Refresh()
        {
            typeof(MainWindowViewModel).GetMethod("RefreshAgentRuns", hidden)!.Invoke(vm, [false]);
            Pump(110);
        }

        DelegatedTaskRecord Native(string id, string title, string scope) =>
            new(id, parent.ThreadId, null, title, Selection, DelegationIsolation.Shared, null,
                DelegatedTaskState.Running, null, now, null, ParentRunId: scope, IsNative: true, NativeScope: scope);
    }
}
