using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarPlanReady()
    {
        const string project = "native-plan-ready-fixture";
        const string proposal = "# Local implementation\n\nChange only the fixture renderer.";
        var fixture = Directory.CreateTempSubdirectory("libercode-sidebar-plan-ready-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.sqlite"));
            store.WriteSetting("project.location:" + project, fixture.FullName);
            var ready = Seed("Actionable native plan", planMode: true);
            var dormant = Seed("Dormant native plan", planMode: false);
            var superseded = Seed("Older native plan", planMode: true);
            store.AppendTurn(superseded, "Complete the follow-up", "No new proposal", Selection,
                execution: new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed));
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(dormant) };
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 820 };
            try
            {
                window.Show(); Pump(220);
                Require(store.GetThread(ready) is { InteractionMode: InteractionMode.Plan, Status: ThreadStatus.Completed } saved &&
                    saved.Turns.Single().Activities.Single().Plan?.ProposedMarkdown == proposal && vm.ActiveThread?.ThreadId == dormant,
                    "the exact actionable proposal is durably settled in an independent inactive conversation");
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var row = Row(ready);
                Require(PlanCaption(row), "the actual native sidebar labels the exact completed actionable proposal Plan Ready");
                Require(row.DataContext is ThreadRow { IsRunning: false } &&
                    !row.GetVisualDescendants().OfType<Control>().Any(child => child.Classes.Contains("runningStatusIcon") && child.IsEffectivelyVisible),
                    "Plan Ready is visible but never pulses or uses the running glyph");
                Require(!PlanCaption(Row(dormant)) && !PlanCaption(Row(superseded)),
                    "an identical dormant proposal and a superseded plan under the same project cannot light the badge");
                Click(window, row, settleMs: 260);
                Require(vm.ActiveThread?.ThreadId == ready, "clicking the actual sidebar row opens its matching conversation");
                window.MouseMove(new Avalonia.Point(2, 2));
                Pump(200);
                Require(PlanCaption(Row(ready)), "the ready caption remains after leaving the row's hover actions");
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                if (!vm.ActiveTurns.Single().ShowWorkDetails)
                    Click(window, VisibleWorkHeader(timeline), settleMs: 330);
                var prepare = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.PrepareProviderPlanImplementationCommand));
                Click(window, prepare);
                Require(vm.ComposerText.EndsWith(proposal, StringComparison.Ordinal) && !vm.IsActiveThreadRunning &&
                    store.GetThread(ready)!.Turns.Count == 1 && store.ReadComposerQueue().Count == 0,
                    "the actual proposal action prepares the exact owned plan without sending it or queueing work");

                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            }
            string Seed(string title, bool planMode)
            {
                var thread = store.CreateThread(project, "Fixture", title, Selection);
                if (planMode) store.SetInteractionMode(thread.ThreadId, InteractionMode.Plan);
                var activity = new List<TurnActivityItem>();
                var plan = new ProviderTurnPlan(ProviderTurnPlanKind.Proposal, "proposal-" + thread.ThreadId, "", [], proposal);
                Require(ProviderTurnPlanProjection.Apply(activity, plan, Time), "fixture supplies a genuine provider plan artifact");
                store.AppendTurn(thread.ThreadId, "Suggest a plan", "Plan available", Selection, activity,
                    execution: new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed), workLog: MakeWork(0));
                return thread.ThreadId;
            }
        }
        finally { fixture.Delete(recursive: true); }

        static bool PlanCaption(Button row) => row.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.IsEffectivelyVisible && text.Classes.Contains("runningStatus") && text.Text is "Plan Ready" or "计划已就绪");
    }
}
