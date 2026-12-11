using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.TestFixtures;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClaudeChecklistReplacement()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string id = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        var root = Directory.CreateTempSubdirectory("libercode-native-claude-checklist-replacement-");
        var working = root.CreateSubdirectory("work");
        var profile = working.CreateSubdirectory("profile");
        var release = Path.Combine(working.FullName, "release-second");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var binary = Path.Combine(root.FullName, "claude-stdio-fixture");
            ClaudeChecklistWireFixture.Write(binary);
            var file = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(file);
            var selection = new ModelSelection("fixture-claude-checklist", ProviderDriverKind.Claude, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Claude", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:checklist-fixture", working.FullName);
            var thread = store.CreateThread("checklist-fixture", "Fixture", "Claude task checklist", selection, RuntimeMode.ApprovalRequired);
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);

            var composer = new Composer { DataContext = vm };
            var timeline = new MessagesTimeline { DataContext = vm };
            var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(composer, 1);
            layout.Children.Add(timeline);
            layout.Children.Add(composer);
            window = new Window { Width = 1150, Height = 980, Content = layout };
            window.Show();
            Pump(180);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            Send("Start the checklist");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "the first real Composer turn completes");
            var first = store.GetThread(thread.ThreadId)!.Turns.Single();
            Require(first.Execution is { Status: ThreadStatus.Completed, SessionId: id, NativeSessionConfirmed: true },
                "a genuinely owned local Claude session is present");
            var old = Checklist(first);
            Require(old.Steps.Select(step => (step.Id, step.Text, step.Status)).SequenceEqual([
                ("task-1", "Inspect", ProviderPlanStepStatus.InProgress), ("task-2", "Implement", ProviderPlanStepStatus.Pending)]),
                "the first persisted real turn keeps both task IDs and their exact state");

            Expand(first.TurnId);
            Await(() => Cards().Any(card => card.DataContext is ProviderTurnPlan plan && plan.ItemId == old.ItemId),
                "the first checklist exists as an actual native work card");
            Require(!Superseded(old.ItemId), "the first completed checklist is initially not superseded");
            Send("Continue the same checklist");
            Await(() => vm.IsActiveThreadRunning && Cards().Any(card => card.DataContext is ProviderTurnPlan plan &&
                plan.ItemId != old.ItemId && plan.Steps.Any(step => step.Text == "Inspected")),
                "the actual resumed turn projects exactly its updated checklist while held before terminal settlement");
            Require(Superseded(old.ItemId), "the old native Claude checklist is visibly superseded by the resumed turn");
            Require(store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "a live replacement is not prematurely durable");
            File.WriteAllText(release, "finish");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                "the resumed turn settles the same replacement");
            using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var rows = fresh.GetThread(thread.ThreadId)!.Turns;
            var next = Checklist(rows[1]);
            Require(rows[0].Execution?.ApplicationRunId != rows[1].Execution?.ApplicationRunId &&
                rows[1].Execution is { Status: ThreadStatus.Completed, SessionId: id } && next.ItemId != old.ItemId &&
                next.Steps.Select(step => (step.Id, step.Text, step.Status)).SequenceEqual([
                    ("task-1", "Inspected", ProviderPlanStepStatus.Completed), ("task-2", "Implement", ProviderPlanStepStatus.Pending)]) &&
                Checklist(rows[0]).Steps.SequenceEqual(old.Steps), "SQLite preserves earlier task values and records a new plan and run");
            var witness = typeof(TurnExecutionInfo).GetProperty("ClaudeChecklistReplaces")?.GetValue(rows[1].Execution);
            Require(Equals(witness?.GetType().GetProperty("ReplacedPlanId")?.GetValue(witness), old.ItemId),
                "the accepted causal replacement survives a fresh SQLite connection");
            var wires = File.ReadAllLines(Path.Combine(working.FullName, "wire.ndjson"));
            Require(wires.Length == 2, "both and only the two explicit Composer inputs reach the inert Claude process");
            using var prior = JsonDocument.Parse(wires[0]);
            using var resumed = JsonDocument.Parse(wires[1]);
            Require(prior.RootElement.GetProperty("resume").ValueKind == JsonValueKind.Null &&
                resumed.RootElement.GetProperty("resume").GetString() == id,
                "only the real second argv uses --resume for the original session");

            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            Pump(130);
            Expand(first.TurnId);
            Await(() => Superseded(old.ItemId), "the earlier work card is superseded again after reopening the real conversation");

            void Expand(string turnId)
            {
                var work = timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Single(view =>
                    view.DataContext is ChatTurnViewModel model && model.Record.TurnId == turnId && view.IsEffectivelyVisible);
                var header = work.FindControl<Button>("TurnWorkHeader")!;
                if (((ChatTurnViewModel)work.DataContext!).IsWorkExpanded) return;
                header.BringIntoView();
                Pump(80);
                Click(window!, header);
            }
            void Send(string text)
            {
                vm.ComposerText = text;
                Pump(90);
                Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the genuine Composer control permits the owned input");
                Click(window!, send);
            }
            IEnumerable<ProviderTurnPlanView> Cards() => timeline.GetVisualDescendants().OfType<ProviderTurnPlanView>()
                .Where(card => card.IsEffectivelyVisible);
            bool Superseded(string itemId) => Cards().Any(card => card.DataContext is ProviderTurnPlan plan &&
                plan.ItemId == itemId && card.FindControl<TextBlock>("SupersededChecklistLabel") is { IsEffectivelyVisible: true });
        }
        finally
        {
            File.WriteAllText(release, "finish");
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
        static ProviderTurnPlan Checklist(ChatTurnRecord turn) => turn.Activities.Select(item => item.Plan).Single(plan => plan is { HasSteps: true })!;
        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 9000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }
}
