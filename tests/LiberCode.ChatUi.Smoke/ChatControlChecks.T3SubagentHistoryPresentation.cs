using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3SubagentHistoryPresentation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("agent-history-fixture", "Fixture", "First parent", Selection);
        var peer = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Second parent", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = parent };
        var coordinator = (DelegationCoordinator)typeof(MainWindowViewModel).GetField("_delegations", hidden)!.GetValue(workspace)!;
        var tasks = (Dictionary<string, DelegatedTaskRecord>)typeof(DelegationCoordinator).GetField("_tasks", hidden)!
            .GetValue(coordinator)!;
        var refresh = typeof(MainWindowViewModel).GetMethod("RefreshAgentRuns", hidden)!;
        var date = new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero);
        var done = Agent("done", parent, "Completed fixture agent", DelegatedTaskState.Completed, 0);
        var failed = Agent("failed", parent, "Failed fixture agent", DelegatedTaskState.Failed, 1);
        var other = Agent("other", peer, "Other parent's fixture agent", DelegatedTaskState.Completed, 2);
        foreach (var task in new[] { failed, other, done }) tasks.Add(task.TaskId, task);

        var details = new ThreadDetails { DataContext = workspace };
        var window = new Window { Content = details, Width = 580, Height = 700 };
        window.Show();
        try
        {
            Refresh();
            var disclosure = details.FindControl<ToggleButton>("PreviousAgentsDisclosure")!;
            var history = details.FindControl<ScrollViewer>("PreviousAgentList")!;
            Require(disclosure.IsEffectivelyVisible && workspace.PreviousAgentCount == 2 &&
                    workspace.ActiveAgentRuns.Count == 0 && workspace.VisibleFinishedAgentRuns.Select(row => row.Task.TaskId)
                        .SequenceEqual(new[] { done.TaskId, failed.TaskId }),
                "the selected parent has exactly its two terminal children sorted by native history creation time");
            workspace.IsPreviousAgentsOpen = true;
            Pump(250);
            var visible = history.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                .Select(text => text.Text).ToArray();
            Require(visible.Contains(done.Title) && visible.Contains(failed.Title) && !visible.Contains(other.Title) &&
                    workspace.VisibleFinishedAgentRuns.All(row => !row.CanStop),
                "real history displays success and failure rows for this parent, without a stop availability on terminal rows");

            workspace.ActiveThread = peer;
            Refresh();
            Require(workspace.VisibleFinishedAgentRuns.Select(row => row.Task.TaskId).SequenceEqual(new[] { other.TaskId }) &&
                    engine.GetThread(parent.ThreadId)!.Turns.Count == 0 && engine.GetThread(peer.ThreadId)!.Turns.Count == 0,
                "selection changes scope only; no agent or task was dispatched");
        }
        finally { window.Close(); }

        void Refresh()
        {
            refresh.Invoke(workspace, [false]);
            Pump(125);
        }

        DelegatedTaskRecord Agent(string id, ThreadRecord owner, string title, DelegatedTaskState state, int seconds) =>
            new(id, owner.ThreadId, null, title, Selection, DelegationIsolation.Shared, null, state,
                null, date.AddSeconds(seconds), date.AddSeconds(seconds + 3), ParentRunId: "synthetic-" + owner.ThreadId);
    }
}
