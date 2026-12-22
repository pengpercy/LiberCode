using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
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
        if (OperatingSystem.IsLinux()) NativeHistoricalChildModifierOpen();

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

    private static void NativeHistoricalChildModifierOpen()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "child-modifier-open";
        const string taskId = "finished-owned-child";
        const string parentDraft = "Keep this parent draft.";
        const string childDraft = "Keep the child's independent draft.";
        using var directory = new TempInspectorFindDirectory();
        var checkout = directory.Root.CreateSubdirectory("checkout").FullName;
        using var store = new SqliteOrchestrationEngine(Path.Combine(directory.Root.FullName, "workspace.sqlite"));
        store.WriteSettings([("project.location:" + project, checkout),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var parent = store.CreateThread(project, "Fixture", "Parent", Selection);
        var child = store.CreateThread(project, "Fixture", "Completed local child", Selection);
        store.WriteComposerDraft(parent.ThreadId, parentDraft);
        store.WriteComposerDraft(child.ThreadId, childDraft);
        var childTurn = store.AppendTurn(child.ThreadId, "Existing child prompt", "Existing child response", Selection,
            execution: new(Selection, null, null, Started: true, Status: ThreadStatus.Completed));
        var workspace = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var coordinator = (DelegationCoordinator)typeof(MainWindowViewModel).GetField("_delegations", hidden)!.GetValue(workspace)!;
        var tasks = (Dictionary<string, DelegatedTaskRecord>)typeof(DelegationCoordinator).GetField("_tasks", hidden)!.GetValue(coordinator)!;
        var now = DateTimeOffset.UtcNow;
        var task = new DelegatedTaskRecord(taskId, parent.ThreadId, child.ThreadId, child.Title, Selection, DelegationIsolation.Shared,
            null, DelegatedTaskState.Completed, null, now.AddMinutes(-1), now, WorkingDirectory: checkout);
        tasks.Add(taskId, task);
        workspace.ActiveThread = null;
        workspace.ActiveThread = workspace.Threads.Single(row => row.ThreadId == parent.ThreadId);
        workspace.IsPreviousAgentsOpen = true;
        var details = new ThreadDetails { DataContext = workspace };
        var window = new Window { Width = 520, Height = 810, Content = details };
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => Card() is { Bounds: { Width: > 0, Height: > 0 } } &&
                workspace.ComposerText == parentDraft, "the real local previous-agent button and parent draft are mounted");
            Click(window, Card()!);
            WaitFor(() => workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread?.ThreadId == child.ThreadId &&
                workspace.IsSideThreadTab && workspace.ComposerText == parentDraft,
                "ordinary click opens the same existing child in side chat without replacing the parent");
            Require(tasks.Remove(taskId), "retire the exact coordinator owner without replacing the displayed row");
            CtrlClick();
            Pump(140);
            Require(workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread?.ThreadId == child.ThreadId &&
                workspace.ComposerText == parentDraft, "a stale mounted row cannot navigate or consume the parent draft");
            tasks.Add(taskId, task);
            CtrlClick();
            WaitFor(() => workspace.ActiveThread?.ThreadId == child.ThreadId && workspace.ComposerText == childDraft &&
                workspace.ActiveTurns.Any(turn => turn.Record.TurnId == childTurn.TurnId),
                "native child Ctrl-click red: a sole Linux Ctrl-click opens the same loaded child and its existing history in the main pane");
            Require(store.ReadComposerDraft(parent.ThreadId) == parentDraft && store.ReadComposerDraft(child.ThreadId) == childDraft &&
                store.GetThread(parent.ThreadId)!.Turns.Count == 0 && store.GetThread(child.ThreadId)!.Turns.Count == 1 &&
                store.ReadComposerQueue().Count == 0,
                "mouse routing neither rewrites either draft nor creates, queues, or sends a message");

            workspace.CloseSideChatTabCommand.Execute(null);
            workspace.SelectThreadCommand.Execute(workspace.Threads.Single(row => row.ThreadId == parent.ThreadId));
            workspace.IsPreviousAgentsOpen = true;
            details = new ThreadDetails { DataContext = workspace };
            window.Content = details;
            WaitFor(() => workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread is null && !workspace.IsSideThreadTab &&
                workspace.ComposerText == parentDraft && Card() is { Bounds: { Width: > 0, Height: > 0 } },
                "returning normally to the parent establishes an empty side pane and a freshly mounted historical child row");
            Card()!.BringIntoView();
            Avalonia.Point? cancelPoint = null;
            WaitFor(() => Card() is { } current && (cancelPoint = FindActualHit(current)) is not null,
                "the remounted parent details exposes a real visible pointer hit on the same historical child row");
            PressCtrlAt(cancelPoint!.Value, RawInputModifiers.None);
            Pump(180);
            Require(workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread is null && !workspace.IsSideThreadTab &&
                workspace.ComposerText == parentDraft && store.ReadComposerDraft(child.ThreadId) == childDraft,
                "Ctrl-left press released without Ctrl is canceled in both panes, leaving the drafts and empty side pane unchanged");

            var mouse = cancelPoint!.Value;
            var outside = new Avalonia.Point(2, window.ClientSize.Height - 2);
            Require(window.InputHitTest(outside) is not Avalonia.Visual outsideHit ||
                outsideHit != Card() && !Card()!.IsVisualAncestorOf(outsideHit),
                "the canceled middle release is actually outside the historical child card");
            MiddleClick(mouse, outside);
            Pump(140);
            Require(workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread is null,
                "middle press released outside cannot open either pane");
            Require(tasks.Remove(taskId), "retire the exact coordinator owner for the middle route");
            MiddleClick(mouse, mouse);
            Pump(140);
            Require(workspace.ActiveThread?.ThreadId == parent.ThreadId && workspace.SideThread is null,
                "middle click on a stale mounted child cannot open either pane");
            tasks.Add(taskId, task);
            MiddleClick(mouse, mouse);
            WaitFor(() => workspace.ActiveThread?.ThreadId == child.ThreadId && workspace.ComposerText == childDraft &&
                workspace.ActiveTurns.Any(turn => turn.Record.TurnId == childTurn.TurnId),
                "native historical child middle open old red: physical middle click must open the exact completed local child in main");
            Require(workspace.SideThread is null && !workspace.IsSideThreadTab &&
                store.ReadComposerDraft(parent.ThreadId) == parentDraft && store.ReadComposerDraft(child.ThreadId) == childDraft &&
                store.GetThread(parent.ThreadId)!.Turns.Count == 0 && store.GetThread(child.ThreadId)!.Turns.Count == 1 &&
                store.ReadComposerQueue().Count == 0,
                "middle activation preserves both drafts and original history, without side reveal, new conversation or dispatch");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        }

        Button? Card() => details.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            button.IsEffectivelyVisible && button.DataContext is AgentRunRow row && row.Task.TaskId == taskId);

        void CtrlClick()
        {
            var button = Card()!;
            var point = Center(button, window);
            Require(window.InputHitTest(point) is Avalonia.Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the pointer still hits the actual historical child row");
            PressCtrlAt(point, RawInputModifiers.Control);
        }

        Avalonia.Point? FindActualHit(Button button)
        {
            if (button.Bounds is not { Width: > 0, Height: > 0 }) return null;
            double[] fractions = [.5, .25, .75];
            foreach (var y in fractions)
                foreach (var x in fractions)
                    if (button.TranslatePoint(new Avalonia.Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } point &&
                        window.InputHitTest(point) is Avalonia.Visual hit &&
                        ReferenceEquals(hit is Button ? hit : hit.GetVisualAncestors().OfType<Button>().FirstOrDefault(), button))
                        return point;
            return null;
        }

        void MiddleClick(Avalonia.Point from, Avalonia.Point to)
        {
            Require(Card() is { } current && window.InputHitTest(from) is Avalonia.Visual hit &&
                (ReferenceEquals(hit, current) || current.IsVisualAncestorOf(hit)),
                "physical middle-button press hits the actual mounted historical child");
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Middle);
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Middle);
        }

        void PressCtrlAt(Avalonia.Point point, RawInputModifiers release)
        {
            window.MouseMove(point, RawInputModifiers.Control);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(point, MouseButton.Left, release);
        }
    }
}
