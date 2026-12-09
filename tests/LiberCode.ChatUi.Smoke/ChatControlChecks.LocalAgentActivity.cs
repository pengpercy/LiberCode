using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void LocalAgentActivity()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("fixture-activity", "Fixture activity", "parent", Selection);
        var child = engine.CreateThread(parent.ProjectId, parent.ProjectName, "child", Selection);
        var other = engine.CreateThread(parent.ProjectId, parent.ProjectName, "unrelated", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = other, IsRunningSectionOpen = true };
        T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, hidden)!.GetValue(owner)!;
        object? Invoke(string name, params object?[] args) => typeof(MainWindowViewModel).GetMethod(name, hidden)!.Invoke(vm, args);
        var coordinator = Field<DelegationCoordinator>(vm, "_delegations");
        var tasks = Field<Dictionary<string, DelegatedTaskRecord>>(coordinator, "_tasks");
        var runs = Field<Dictionary<string, CancellationTokenSource>>(vm, "_liveRuns");
        var pending = Field<Dictionary<string, PendingPreviewAction>>(vm, "_pendingActions");
        using var parentRun = new CancellationTokenSource();
        using var childRun = new CancellationTokenSource();
        var now = DateTimeOffset.UtcNow;
        runs[child.ThreadId] = childRun;
        var question = (ProviderUserQuestion)Activator.CreateInstance(typeof(ProviderUserQuestion), hidden, null,
            ["fixture-question", new ProviderUserQuestionItem[] { new("input", "PRIVATE_HEADING", "PRIVATE_BODY", false,
                [new("choice", "PRIVATE_CHOICE")]) }], null)!;
        var approval = (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval), hidden, null,
            ["PRIVATE_TOOL", "PRIVATE_ACTION", childRun.Token, TimeSpan.FromMinutes(1)], null)!;
        var childApproval = new PendingPreviewAction(true);
        typeof(PendingPreviewAction).GetProperty("Approval", hidden)!.SetValue(childApproval, approval);
        var task = new DelegatedTaskRecord("fixture-child", parent.ThreadId, child.ThreadId, "private title",
            Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Waiting, null, now, null,
            PendingApprovalId: approval.Id);
        tasks.Add(task.TaskId, task);
        pending.Add(child.ThreadId, childApproval);

        void Change(ThreadRecord record, ThreadStatus status, bool settled)
        {
            var index = vm.Threads.ToList().FindIndex(row => row.ThreadId == record.ThreadId);
            vm.Threads[index] = vm.Threads[index] with { Status = status, IsSettled = settled };
        }

        Change(parent, ThreadStatus.Completed, settled: true);
        Change(child, ThreadStatus.Waiting, settled: false);
        Change(other, ThreadStatus.Waiting, settled: false);
        Invoke("UpdateThreadRows", false);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 460, Height = 730, Content = sidebar };
        window.Show();
        try
        {
            Pump(215);
            ThreadRow OnlyParent() => vm.RunningThreads.Single(row => row.Thread.ThreadId == parent.ThreadId);
            ThreadRow ActionableParent() => vm.RecentThreads.Single(row => row.Thread.ThreadId == parent.ThreadId);
            Require(ActionableParent() is { HasPendingTitleInput: true, IsRunning: true } &&
                vm.RunningThreads.All(row => row.Thread.ThreadId != child.ThreadId && row.Thread.ThreadId != parent.ThreadId) &&
                !vm.RunningThreads.Single(row => row.Thread.ThreadId == other.ThreadId).HasPendingTitleInput,
                "an owned child approval keeps its parent actionable outside the folded Working shelf");
            var rowButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == parent.ThreadId);
            Click(window, rowButton);
            Require(vm.ActiveThread?.ThreadId == parent.ThreadId && !vm.HasPendingPreviewAction,
                "activating the parent awareness row routes by exact thread, without transplanting child approval or payload");
            Require(!sidebar.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text?.Contains("PRIVATE_", StringComparison.Ordinal) == true),
                "sidebar exposes phase labels, not private request contents");

            runs[parent.ThreadId] = parentRun;
            Require(Equals(Invoke("ShowProviderQuestion", parent.ThreadId, parentRun, question), true),
                "the actual provider-question projection accepts an owned synthetic request");
            Change(parent, ThreadStatus.Running, settled: true);
            Invoke("UpdateThreadRows", false);
            Require((ActionableParent().Status is "等待你的回答" or "Waiting for your answer") &&
                vm.RunningThreads.All(row => row.Thread.ThreadId != parent.ThreadId) && vm.HasProviderQuestion,
                "input is displayed even while the settled run is still working");
            Require(Equals(Invoke("ClearProviderQuestion", parent.ThreadId, question), true), "owned request can clear without sending");
            tasks[task.TaskId] = task with { PendingApprovalId = "different-id" };
            Change(parent, ThreadStatus.Completed, settled: true);
            Invoke("UpdateThreadRows", false);
            Require(!vm.HasProviderQuestion && (OnlyParent().Status is "运行中" or "Working"),
                "stale approval does not remain actionable and an active owned child still holds the phase");
            tasks[task.TaskId] = task with { State = DelegatedTaskState.Completed, CompletedAt = now };
            pending.Remove(child.ThreadId);
            Invoke("UpdateThreadRows", false);
            Require(vm.RunningThreads.All(row => row.Thread.ThreadId != parent.ThreadId) &&
                vm.SettledThreads.Single(row => row.Thread.ThreadId == parent.ThreadId).HasPendingTitleInput == false,
                "finished activity retires to settled history without creating a message or wake");
            vm.MarkUnread(parent);
            window.MouseMove(new Avalonia.Point(1, 1));
            Pump(80);
            Require(VisibleTerminalCaption() is "已完成" or "Completed",
                "unseen completion is labeled independently of its age");
            Change(parent, ThreadStatus.Failed, settled: true);
            Invoke("UpdateThreadRows", false);
            Pump(80);
            Require(VisibleTerminalCaption() is "失败" or "Failed",
                "an unseen failure never inherits the completion label");
            string? VisibleTerminalCaption() => sidebar.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && block.Classes.Contains("runningStatus") &&
                block.DataContext is ThreadRow row && row.Thread.ThreadId == parent.ThreadId)?.Text;
            foreach (var liveStatus in new[] { ThreadStatus.Starting, ThreadStatus.Running, ThreadStatus.Waiting })
            {
                Change(parent, liveStatus, settled: true);
                Invoke("UpdateThreadRows", false);
                Require(OnlyParent().IsRunning && !OnlyParent().HasPendingTitleInput,
                    "settled live work remains visible without inventing a pending request");
            }
            Require(engine.GetThread(parent.ThreadId)!.Turns.Count == 0 && engine.GetThread(child.ThreadId)!.Turns.Count == 0,
                "local presentation and routing did not dispatch a turn");
        }
        finally
        {
            window.Close();
            question.TryCancel();
        }
    }
}
