using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarSubagentCount()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var parent = engine.CreateThread("fixture-subagents", "A deliberately long local project name", "Working with subagents", Selection);
        var solo = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Solo working thread", Selection);
        var child = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Only visible from parent", Selection);
        var unrelated = engine.CreateThread(parent.ProjectId, parent.ProjectName, "Unrelated settled parent", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = solo, IsRunningSectionOpen = true };
        var delegations = (DelegationCoordinator)typeof(MainWindowViewModel).GetField("_delegations", hidden)!.GetValue(vm)!;
        var records = (Dictionary<string, DelegatedTaskRecord>)typeof(DelegationCoordinator).GetField("_tasks", hidden)!.GetValue(delegations)!;
        var now = DateTimeOffset.UtcNow;
        var local = new DelegatedTaskRecord("local-attempt", parent.ThreadId, child.ThreadId, child.Title, Selection,
            DelegationIsolation.Shared, null, DelegatedTaskState.Running, null, now, null);
        records.Add(local.TaskId, local);
        records.Add("duplicate-child", local with { TaskId = "duplicate-child" });
        SetStatus(parent, ThreadStatus.Running);
        SetStatus(solo, ThreadStatus.Running);
        SetStatus(unrelated, ThreadStatus.Completed);
        foreach (var id in new[] { "first", "second", "third", "third" })
            Update(parent, id, DelegatedTaskState.Running);
        Update(parent, "old-finished", DelegatedTaskState.Completed);
        Update(unrelated, "first", DelegatedTaskState.Running);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 256, Height = 730, Content = sidebar };
        try
        {
            window.Show();
            window.MouseMove(new Point(1, 1));
            Await(() => Row(parent) is not null && Row(solo) is not null, "both actual Working shelf rows are visible");
            Await(() => Badge(parent)?.Text == "4", "the native Working row renders four distinct owned running subagents");
            CheckLabel(Badge(parent)!, 4);
            Require(Badge(solo) is null && Row(child) is null, "solo work has no count badge and delegated rows remain under their parent");
            Update(parent, "first", DelegatedTaskState.Completed);
            Await(() => Badge(parent)?.Text == "3", "settling one owned agent refreshes the actual badge to three");
            CheckLabel(Badge(parent)!, 3);
            Require(Badge(solo) is null && engine.GetThread(parent.ThreadId)!.Turns.Count == 0 &&
                engine.GetThread(solo.ThreadId)!.Turns.Count == 0, "passive sidebar rendering never sends or invents work");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void SetStatus(ThreadRecord thread, ThreadStatus status)
        {
            var index = vm.Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
            vm.Threads[index] = vm.Threads[index] with { Status = status, IsSettled = status == ThreadStatus.Completed };
        }

        void Update(ThreadRecord owner, string id, DelegatedTaskState state) =>
            delegations.ApplyNative(owner.ThreadId, "fixture-run", id, "private fixture label", Selection, state, null);

        Button? Row(ThreadRecord owner) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == owner.ThreadId);

        TextBlock? Badge(ThreadRecord owner) => Row(owner)?.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(block => block.Name == "RunningSubagentBadge" && block.IsEffectivelyVisible);

        void CheckLabel(TextBlock badge, int count)
        {
            var expectedName = new[] { $"{count} subagents running", $"{count} 个子代理正在运行" };
            var origin = badge.TranslatePoint(default, sidebar);
            Require(AutomationProperties.GetName(badge) is { } name && expectedName.Contains(name, StringComparer.Ordinal) &&
                origin is { X: >= 0 } point && badge.Bounds.Width > 0 && point.X + badge.Bounds.Width <= sidebar.Bounds.Width + 0.5,
                "the native badge has its exact accessible name and is not horizontally clipped at 256 DIP");
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var attempt = 0; attempt < 100 && !ready(); attempt++) Pump(20);
            Require(ready(), reason);
        }
    }
}
