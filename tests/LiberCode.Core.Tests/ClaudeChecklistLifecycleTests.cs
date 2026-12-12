using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.TestFixtures;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeChecklistLifecycleTests
{
    [Fact]
    public async Task ActualClaudeWireGeneratesOneChecklistWithThreeUpdatesThenOneNewResumedSnapshot()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3")) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-checklist-wire-");
        try
        {
            var home = root.CreateSubdirectory("profile");
            var executable = Path.Combine(root.FullName, "claude-stdio-fixture");
            ClaudeChecklistWireFixture.Write(executable);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "release-second"), "finish");
            var launch = new ProviderLaunch(executable, [], new Dictionary<string, string>
                { ["CLAUDE_CONFIG_DIR"] = home.FullName })
            {
                RemovedEnvironment = ["CLAUDE_CODE_TASK_LIST_ID", "LIBERCODE_CLAUDE_DYNAMIC_MCP", "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"]
            };
            var current = new ProviderTurnRequest(root.FullName, "Begin", new("fixture", ProviderDriverKind.Claude, "fixture-model", ""),
                RuntimeMode.ApprovalRequired, InteractionMode.Default, launch, ConversationOwnerId: "thread:fixture");
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var driver = new ClaudeCliDriver();
            var first = await Read(current);
            var second = await Read(current with { Prompt = "Continue", RequireExactResume = true,
                ResumeSessionId = ClaudeChecklistWireFixture.Session });
            var initial = first.Where(evt => evt.Kind == ProviderStreamEventKind.PlanUpdated).Select(evt => evt.Plan!).ToArray();
            Assert.Equal(3, initial.Length);
            Assert.Single(initial.Select(plan => plan.ItemId).Distinct(StringComparer.Ordinal));
            Assert.Equal(new[]
            {
                new ProviderPlanStep("Inspect", ProviderPlanStepStatus.InProgress) { Id = "task-1" },
                new ProviderPlanStep("Implement", ProviderPlanStepStatus.Pending) { Id = "task-2" }
            }, initial[^1].Steps);
            var later = Assert.Single(second, evt => evt.Kind == ProviderStreamEventKind.PlanUpdated).Plan!;
            Assert.NotEqual(initial[^1].ItemId, later.ItemId);
            Assert.Equal(new[]
            {
                new ProviderPlanStep("Inspected", ProviderPlanStepStatus.Completed) { Id = "task-1" },
                new ProviderPlanStep("Implement", ProviderPlanStepStatus.Pending) { Id = "task-2" }
            }, later.Steps);
            Assert.Contains(first, evt => evt is { Kind: ProviderStreamEventKind.Completed, Text: "Fixture reply" });
            Assert.Contains(second, evt => evt is { Kind: ProviderStreamEventKind.Completed, Text: "Fixture reply" });
            var wire = await File.ReadAllLinesAsync(Path.Combine(root.FullName, "wire.ndjson"), stop.Token);
            Assert.Equal(2, wire.Length);
            using var a = JsonDocument.Parse(wire[0]);
            using var b = JsonDocument.Parse(wire[1]);
            Assert.Equal(JsonValueKind.Null, a.RootElement.GetProperty("resume").ValueKind);
            Assert.Equal(ClaudeChecklistWireFixture.Session, b.RootElement.GetProperty("resume").GetString());
            Assert.Equal("Continue", Assert.Single(b.RootElement.GetProperty("content").EnumerateArray()).GetProperty("text").GetString());

            async Task<List<ProviderStreamEvent>> Read(ProviderTurnRequest request) => await ExecutableFixture.RunAsync(async () =>
            {
                var events = new List<ProviderStreamEvent>();
                await foreach (var evt in driver.ExecuteTurnAsync(request, stop.Token)) events.Add(evt);
                return events;
            });
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExactOwnedChecklistReplacementSurvivesReopenAndRejectsAStaleWriter()
    {
        var root = Directory.CreateTempSubdirectory("libercode-claude-checklist-lifecycle-");
        var path = Path.Combine(root.FullName, "fixture.db");
        var selection = new ModelSelection("exact-instance", ProviderDriverKind.Claude, "first-model", "");
        var nextModel = selection with { ModelId = "next-model" };
        try
        {
            using var first = new SqliteOrchestrationEngine(path);
            using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var thread = first.CreateThread("fixture", "Fixture", "Two SQLite connections", selection);
            var planA = Plan("Inspect", ProviderPlanStepStatus.InProgress);
            var old = first.AppendTurn(thread.ThreadId, "Begin", "Task list.", selection, [Activity(planA)], execution: Exec(selection));
            var initial = first.GetEvents(thread.ThreadId).Where(evt => evt.EventType == "turn.completed").Single().PayloadJson;
            using (var json = JsonDocument.Parse(initial))
                Assert.False(json.RootElement.GetProperty("execution").TryGetProperty("claudeChecklistReplaces", out _));
            var planB = Plan("Inspected", ProviderPlanStepStatus.Completed);
            var planC = Plan("Stale out-of-order snapshot", ProviderPlanStepStatus.InProgress);
            var stale = Edge(Exec(selection), old.TurnId, planA.ItemId, planC.ItemId);
            var winner = second.AppendTurn(thread.ThreadId, "Continue with another model.", "Done.", nextModel, [Activity(planB)],
                execution: Edge(Exec(nextModel), old.TurnId, planA.ItemId, planB.ItemId));
            var staleTurn = first.AppendTurn(thread.ThreadId, "Old snapshot.", "Arrived late.", selection, [Activity(planC)], execution: stale);
            Assert.Null(Receipt(staleTurn.Execution!));
            Assert.True(typeof(TurnExecutionInfo).GetProperty("ClaudeChecklistDetached")?.GetValue(staleTurn.Execution) is true);

            var unrelatedPlan = Plan("Not the same profile.", ProviderPlanStepStatus.Completed);
            var foreign = second.AppendTurn(thread.ThreadId, "Foreign profile.", "Done.", selection, [Activity(unrelatedPlan)],
                execution: Edge(Exec(selection, "foreign-scope"), winner.TurnId, planB.ItemId, unrelatedPlan.ItemId));
            Assert.Null(Receipt(foreign.Execution!));

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var record = reopened.GetThread(thread.ThreadId)!;
            Assert.Equal(4, record.Turns.Count);
            var target = record.Turns[1];
            var accepted = Receipt(target.Execution!);
            Assert.NotNull(accepted);
            Assert.Equal(old.TurnId, Member(accepted, "ReplacedTurnId"));
            Assert.Equal(planA.ItemId, Member(accepted, "ReplacedPlanId"));
            Assert.Equal(planB.ItemId, Member(accepted, "NewPlanId"));
            Assert.Equal(initial, reopened.GetEvents(thread.ThreadId).First(evt => evt.EventType == "turn.completed").PayloadJson);
            Assert.Equal(ProviderPlanStepStatus.InProgress, Assert.Single(record.Turns[0].Activities).Plan!.Steps[0].Status);
            Assert.Equal(ProviderPlanStepStatus.Pending, Assert.Single(target.Activities).Plan!.Steps[1].Status);

            var fork = reopened.ForkThread(thread.ThreadId, "Synthetic fork", winner.TurnId);
            Assert.All(fork.Turns, copied =>
            {
                Assert.True(copied.IsInherited);
                Assert.Null(Receipt(copied.Execution!));
            });
        }
        finally { root.Delete(recursive: true); }

        static object? Receipt(TurnExecutionInfo row) =>
            typeof(TurnExecutionInfo).GetProperty("ClaudeChecklistReplaces")?.GetValue(row);
        static object? Member(object value, string name) => value.GetType().GetProperty(name)?.GetValue(value);
        static TurnExecutionInfo Edge(TurnExecutionInfo row, string turn, string before, string next)
        {
            var field = typeof(TurnExecutionInfo).GetProperty("ClaudeChecklistReplaces");
            Assert.NotNull(field);
            field.SetValue(row, Activator.CreateInstance(field.PropertyType, turn, before, next));
            return row;
        }
        static TurnExecutionInfo Exec(ModelSelection model, string scope = "exact-scope") =>
            new(model, null, null, scope, "fixture-native-claude-session", ThreadStatus.Completed,
                ProviderCompletedAt: DateTimeOffset.UtcNow, ApplicationRunId: Guid.NewGuid().ToString("N"), NativeSessionConfirmed: true);
        static ProviderTurnPlan Plan(string text, ProviderPlanStepStatus status) =>
            new(ProviderTurnPlanKind.TodoList, "claude-tasks-" + Guid.NewGuid().ToString("N"), "",
                [new(text, status) { Id = "task-1" }, new("Implement", ProviderPlanStepStatus.Pending) { Id = "task-2" }], "");
        static TurnActivityItem Activity(ProviderTurnPlan plan) =>
            new("provider-plan:checklist", ActivityKind.Plan, "Task list", "", "fixture", Plan: plan);
    }
}
