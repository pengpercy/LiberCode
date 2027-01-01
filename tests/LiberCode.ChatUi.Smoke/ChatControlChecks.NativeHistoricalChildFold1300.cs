using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFeed.test.ts:1300. A local synthetic persisted completed
    // parent/child receipt is rendered by the actual native timeline.
    // Live/mixed cards are synthetic typed presentation records only; no
    // pending task is persisted/recovered, launched, or clicked.
    internal static void NativeHistoricalChildFold1300()
    {
        const string prompt = "Run checks";
        const string final = "Done";
        const string run = "run-1";
        const string commandTitle = "vp check";
        var started = new DateTimeOffset(2026, 6, 20, 0, 0, 1, TimeSpan.Zero);
        var ended = started.AddSeconds(4);
        using var temp = new TempInspectorFindDirectory();
        var path = Path.Combine(temp.Root.FullName, "history.sqlite");
        using var db = new SqliteOrchestrationEngine(path);
        // Register an actual synthetic local project using the ordinary
        // insert-only SQLite API. The empty temporary directory is removed
        // before any desktop exists; all subsequent identity checks concern
        // saved metadata, not a checkout probe or file opening.
        var projectId = Guid.NewGuid().ToString("N");
        var registered = temp.Root.CreateSubdirectory("registered-local-1300");
        var projectRoot = registered.FullName;
        Require(db.TryRegisterLocalProject(projectId, projectRoot, out _),
            "exact temporary fixture project registered as a local project");
        var projectSettings = new ProjectConfiguration { RemoteHost = "" }.Serialize();
        db.WriteSetting(ProjectConfiguration.SettingKey(projectId), projectSettings);
        db.WriteSetting("providers.configured", "[]");
        db.WriteSetting("providers.enableUpdateChecks", "false");
        registered.Delete(); // only the brand-new empty synthetic directory
        var command = new TurnActivityItem("item-command", ActivityKind.Command, commandTitle, commandTitle,
            "2026-06-20T00:00:02.000Z", CommandOutput: "ok", Lifecycle: TurnActivityLifecycle.Completed)
            { CommandExitCode = 0 };
        var live = SaveParent("Running child", true);
        var mixed = SaveParent("Mixed children", true);
        var standalone = SaveParent("No recorded work", false);
        var finished = SaveParent("Completed child", true);

        // Only the target's completed task is written. Opening the real
        // static-preview coordinator can adopt that receipt without recovering
        // or running any pending child. The other cases use inert card VMs.
        var actualChild = Child(finished.Id, "item-done", false, 2);
        db.WriteDelegatedTask(actualChild);
        var liveCard = Child(live.Id, "item-live", true, 2);
        var mixedDone = Child(mixed.Id, "item-done", false, 2);
        var mixedLive = Child(mixed.Id, "item-live", true, 3);
        var standaloneCard = Child(standalone.Id, "item-done", false, 2);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var savedTask = observer.ReadDelegatedTasks().Single();
        var childBaseline = observer.GetThread(actualChild.ChildThreadId!)!;
        var parentBaseline = observer.GetThread(finished.Id)!;
        Require(savedTask == actualChild && savedTask.ParentThreadId == parentBaseline.ThreadId &&
            savedTask.ParentRunId == run && savedTask.ChildThreadId == childBaseline.ThreadId &&
            childBaseline.Status == ThreadStatus.Completed && childBaseline.ProjectId == projectId &&
            childBaseline.DeviceLabel == Environment.MachineName && parentBaseline.ProjectId == projectId &&
            parentBaseline.DeviceLabel == Environment.MachineName && childBaseline.Turns.Count == 0 &&
            RegisteredLocalMetadata() && observer.ReadComposerQueue().Count == 0,
            "isolated SQLite contains only a completed historical child receipt; no pending task exists");

        var vm = new MainWindowViewModel(db, staticPreview: true);
        vm.Settings.StopProviderBackgroundRefresh();
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1000, Height = 820, Content = timeline };
        try
        {
            window.Show(); window.Activate();
            CheckGuard(live, [liveCard], true);
            CheckGuard(mixed, [mixedDone, mixedLive], true);
            CheckGuard(standalone, [standaloneCard], false);
            Require(HistoryIntact(), "actual guard display left all synthetic saved records untouched");
            Console.WriteLine("Native historical child fold 1300 controls: running and mixed children remain visible during ordinary work folding; standalone no-work card remains visible.");

            // Target cards now come from the actual local coordinator's
            // completed SQLite receipt, not a fixture-injected card setter.
            var (turn, header) = Mount(finished);
            var historical = turn.HistoricalAgents.Single();
            Require(historical.Row.Task == actualChild && !historical.Row.Task.IsNative &&
                !historical.Row.Task.IsActive && historical.Row.Task.ParentThreadId == finished.Id &&
                historical.Row.Task.ParentRunId == run && historical.Row.Task.ChildThreadId == childBaseline.ThreadId &&
                turn.Record.Execution is { Status: ThreadStatus.Completed, ApplicationRunId: run } &&
                turn.Record.Activities.SequenceEqual([command]) && !turn.IsLive && !turn.Record.IsInherited &&
                header.IsEffectivelyVisible && turn.ShowWorkHeader && !turn.ShowWorkDetails &&
                !turn.IsWorkExpanded && Final().SourceText == final && RegisteredLocalMetadata() && HistoryIntact(),
                "exact mounted finished-only child has completed local durable same-run ownership and ordinary collapsed work");
            Console.WriteLine("Native historical child fold 1300 preflight: actual saved completed child, exact ordinary parent work fold and mounted final, no pending execution.");

            if (VisibleCards(turn).Select(CardId).SequenceEqual([actualChild.TaskId]))
                Console.WriteLine("Native historical child fold 1300 old outcome: finished-only historical child remains visible beside the closed ordinary work fold.");

            Require(VisibleCards(turn).Length == 0,
                "Native historical child fold 1300 regression: wholly completed historical children belong to the collapsed ordinary work disclosure");

            var originalFinal = Final();
            PressHeader(header);
            WaitFor(() => turn.ShowWorkDetails && VisibleCards(turn).Select(CardId).SequenceEqual([actualChild.TaskId]),
                "opening the ordinary work disclosure reveals the exact completed historical card");
            var button = VisibleCards(turn).Single();
            Require(ReferenceEquals(button.DataContext, historical) && ReferenceEquals(originalFinal, Final()) &&
                button.Focus(), "the exact existing historical button and final remain owned; focus only, no child open");
            Pump(80);
            Require(button.IsFocused && HistoryIntact(),
                "expanded completed card remains visible/focused until the explicit collapse gesture");
            PressHeader(header);
            WaitFor(() => !turn.ShowWorkDetails && VisibleCards(turn).Length == 0,
                "explicit physical close folds the completed historical card again");
            Require(ReferenceEquals(originalFinal, Final()) && turn.HistoricalAgents.Single() == historical &&
                HistoryIntact(), "folding changes neither child ownership nor saved ordinary work/final");
            Console.WriteLine("Native historical child fold 1300 accepted: exact persisted finished-only card folds, explicit physical expansion restores it, focused card remains until explicit collapse; live/mixed/no-work and durable source retained.");
        }
        finally { window.Close(); vm.CloseOrchestration(); }

        (string Id, ChatTurnRecord Record) SaveParent(string title, bool work)
        {
            var owner = db.CreateThread(projectId, "Fixture", title, Selection);
            var record = db.AppendTurn(owner.ThreadId, prompt, final, Selection, work ? [command] : [],
                execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: run),
                workLog: new(started.ToString("O"), 4000, [], final, AssistantUpdatedAt: ended.ToString("O")));
            return (owner.ThreadId, record);
        }

        DelegatedTaskRecord Child(string parent, string id, bool running, int second)
        {
            var child = db.CreateThread(projectId, "Fixture", "Child " + id, Selection);
            var time = started.AddSeconds(second);
            return new(id, parent, child.ThreadId, "Inspect " + id, Selection, DelegationIsolation.Shared, null,
                running ? DelegatedTaskState.Running : DelegatedTaskState.Completed, null, time,
                running ? null : time, ParentRunId: run, WakeParent: false, IsNative: false, StartedAt: time);
        }

        bool RegisteredLocalMetadata() =>
            observer.ReadProjectLocations().Count == 1 &&
            observer.ReadProjectLocations().GetValueOrDefault(projectId) == projectRoot &&
            observer.ReadSetting(ProjectConfiguration.SettingKey(projectId)) == projectSettings &&
            ProjectConfiguration.Read(projectSettings).RemoteHost == "" &&
            observer.ReadSetting("providers.configured") == "[]" &&
            observer.ReadSetting("providers.enableUpdateChecks") == "false" &&
            !Directory.Exists(projectRoot) && !File.Exists(projectRoot);

        bool HistoryIntact()
        {
            var currentTask = observer.ReadDelegatedTasks().SingleOrDefault();
            var child = observer.GetThread(childBaseline.ThreadId);
            return RegisteredLocalMetadata() && currentTask == savedTask &&
                child is { Status: ThreadStatus.Completed, Turns.Count: 0 } &&
                child.ProjectId == projectId && child.DeviceLabel == Environment.MachineName &&
                new[] { live, mixed, standalone, finished }.All(fixture =>
                {
                    var owner = observer.GetThread(fixture.Id);
                    var actual = owner?.Turns.SingleOrDefault();
                    return owner is { ProjectId: var savedProject, DeviceLabel: var savedDevice } &&
                        savedProject == projectId && savedDevice == Environment.MachineName && actual is not null && actual.TurnId == fixture.Record.TurnId &&
                        actual.UserMessage == prompt && actual.AssistantMarkdown == final &&
                        actual.Activities.SequenceEqual(fixture.Record.Activities) &&
                        actual.WorkLog?.FinalMarkdown == final && actual.WorkLog?.DurationMilliseconds == 4000 &&
                        actual.Execution is { Status: ThreadStatus.Completed, ApplicationRunId: run };
                }) && observer.ReadComposerQueue().Count == 0;
        }

        (ChatTurnViewModel Turn, Button Header) Mount((string Id, ChatTurnRecord Record) fixture)
        {
            vm.ActiveThread = observer.GetThread(fixture.Id)!;
            var model = vm.ActiveTurns.Single();
            WaitFor(() => vm.ActiveThread?.ThreadId == fixture.Id &&
                timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view => ReferenceEquals(view.DataContext, model)) &&
                timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(text => text.IsEffectivelyVisible &&
                    text.Bounds.Height > 0 && text.ChatPlainText == prompt &&
                    text.GetVisualAncestors().OfType<Control>().Any(c => ReferenceEquals(c.DataContext, model))) &&
                timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body => body.IsEffectivelyVisible &&
                    body.Bounds.Height > 0 && ReferenceEquals(body.Turn, model) && body.SourceText == final),
                "actual owned settled parent mounts its user and final controls");
            var log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>()
                .Single(view => ReferenceEquals(view.DataContext, model));
            return (model, log.FindControl<Button>("TurnWorkHeader")!);
        }

        MarkdownBody Final() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(body =>
            body.IsEffectivelyVisible && body.Bounds.Height > 0 && vm.ActiveTurns.Count == 1 &&
            ReferenceEquals(body.Turn, vm.ActiveTurns[0]) && body.SourceText == final);

        Button[] VisibleCards(ChatTurnViewModel turn) => timeline.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                button.DataContext is HistoricalAgentCard card && turn.HistoricalAgents.Any(owner => ReferenceEquals(card, owner)))
            .OrderBy(button => button.TranslatePoint(default, timeline)?.Y ?? double.MaxValue).ToArray();

        static string CardId(Button button) => ((HistoricalAgentCard)button.DataContext!).Row.Task.TaskId;

        void CheckGuard((string Id, ChatTurnRecord Record) fixture, DelegatedTaskRecord[] tasks, bool hasWork)
        {
            var (turn, header) = Mount(fixture);
            turn.HistoricalAgents = tasks.Select(task => new HistoricalAgentCard(new AgentRunRow(task, null))).ToArray();
            WaitFor(() => VisibleCards(turn).Select(CardId).SequenceEqual(tasks.Select(task => task.TaskId)),
                "actual mounted synthetic local running, mixed or standalone historical card controls");
            Require(header.IsEffectivelyVisible == hasWork && turn.ShowWorkHeader == hasWork &&
                !turn.ShowWorkDetails && turn.HistoricalAgents.Select(card => card.Row.Task).SequenceEqual(tasks) &&
                VisibleCards(turn).All(button =>
                {
                    var card = (HistoricalAgentCard)button.DataContext!;
                    return button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                        text.Text == card.Status);
                }) && Final().SourceText == final,
                "running/mixed and standalone cards preserve ordinary actual visible status and ordering");
            if (hasWork)
            {
                PressHeader(header);
                WaitFor(() => turn.ShowWorkDetails && VisibleCards(turn).Select(CardId).SequenceEqual(tasks.Select(task => task.TaskId)),
                    "physical open preserves every actual running/mixed historical card");
                PressHeader(header);
                WaitFor(() => !turn.ShowWorkDetails && VisibleCards(turn).Select(CardId).SequenceEqual(tasks.Select(task => task.TaskId)),
                    "physical close preserves every actual running/mixed historical card");
            }
        }

        void PressHeader(Button header)
        {
            window.MouseMove(new Point(10, 10));
            Pump(120);
            header.BringIntoView();
            Pump(150);
            Point? point = null;
            WaitFor(() =>
            {
                foreach (var y in new[] { .5, .25, .75 })
                    foreach (var x in new[] { .5, .25, .75 })
                        if (header.TranslatePoint(new Point(header.Bounds.Width * x, header.Bounds.Height * y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, header) || header.IsVisualAncestorOf(hit)))
                        { point = at; return true; }
                return false;
            }, "actual ordinary work header owns physical pointer hit");
            window.MouseMove(point!.Value);
            Require(window.InputHitTest(point.Value) is Visual current &&
                (ReferenceEquals(current, header) || header.IsVisualAncestorOf(current)) &&
                !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled),
                "same actual ordinary work header owns physical down/up after pointer movement");
            window.MouseDown(point.Value, MouseButton.Left);
            window.MouseUp(point.Value, MouseButton.Left);
            Pump(320);
        }
    }
}
