using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeTaskChecklistTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumedTaskUpdateRecoversOnePersistedChecklist(bool legacySessionDirectory)
    {
        if (OperatingSystem.IsWindows()) return;
        const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        const string owner = "thread:task-fixture";
        var root = Directory.CreateTempSubdirectory("libercode-claude-task-restart-");
        try
        {
            var config = root.CreateSubdirectory("claude");
            var listId = legacySessionDirectory ? session : "thread-task-fixture";
            var store = config.CreateSubdirectory(Path.Combine("tasks", listId));
            await File.WriteAllTextAsync(Path.Combine(store.FullName, "2.json"),
                """{"id":"2","subject":"Implement","status":"completed","description":"","blocks":[],"blockedBy":[]}""");
            await File.WriteAllTextAsync(Path.Combine(store.FullName, "1.json"),
                """{"id":"1","subject":"Inspect","status":"completed","description":"","blocks":[],"blockedBy":[]}""");
            await File.WriteAllTextAsync(Path.Combine(store.FullName, "3.json"),
                """{"id":"3","subject":"Internal","status":"pending","metadata":{"_internal":true}}""");
            await File.WriteAllTextAsync(Path.Combine(store.FullName, "4.json"), "{");
            store.CreateSubdirectory("5.json");
            var unrelated = config.CreateSubdirectory(Path.Combine("tasks", "another-local-list"));
            await File.WriteAllTextAsync(Path.Combine(unrelated.FullName, "1.json"),
                """{"id":"1","subject":"Unrelated fixture","status":"pending"}""");

            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), """
                #!/bin/sh
                IFS= read -r initialize || exit 2
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                cat <<'NDJSON'
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_1","name":"TaskUpdate","input":{"taskId":"2","status":"completed"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_1","content":"Done."}]},"tool_use_result":{"success":true,"taskId":"2","updatedFields":["status"]}}
                {"type":"result","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","result":"fixture done","is_error":false}
                NDJSON
                """);
            var launch = new ProviderLaunch(executable, [], new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = config.FullName })
            {
                RemovedEnvironment = ["CLAUDE_CODE_TASK_LIST_ID"]
            };
            var request = new ProviderTurnRequest(root.FullName, "Resume implementing.",
                new("fixture", ProviderDriverKind.Claude, "fixture-model", "default"), RuntimeMode.ApprovalRequired,
                InteractionMode.Default, launch, ResumeSessionId: session, ConversationOwnerId: owner, RequireExactResume: true);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                await foreach (var item in new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token))
                    received.Add(item);
                return received;
            });
            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed && evt.Text == "fixture done");
            var plan = Assert.Single(events, evt => evt.Kind == ProviderStreamEventKind.PlanUpdated).Plan!;
            Assert.Equal(new[] { "Inspect", "Implement" }, plan.Steps.Select(step => step.Text));
            Assert.All(plan.Steps, step => Assert.Equal(ProviderPlanStepStatus.Completed, step.Status));

            var activity = new List<TurnActivityItem>();
            Assert.True(ProviderTurnPlanProjection.Apply(activity, plan, "fixture"));
            var dbPath = Path.Combine(root.FullName, "history.sqlite");
            string threadId;
            using (var database = new SqliteOrchestrationEngine(dbPath))
            {
                threadId = database.CreateThread("fixture", "Fixture", "Resumed tasks", request.Selection).ThreadId;
                database.AppendTurn(threadId, request.Prompt, "fixture done", request.Selection, activities: activity);
            }
            using var reopened = new SqliteOrchestrationEngine(dbPath);
            var restored = Assert.Single(Assert.Single(reopened.GetThread(threadId)!.Turns).Activities).Plan!;
            Assert.Equal(plan.Steps.ToArray(), restored.Steps.ToArray());
            using var completed = JsonDocument.Parse(Assert.Single(reopened.GetEvents(threadId),
                item => item.EventType == "turn.completed").PayloadJson);
            var steps = completed.RootElement.GetProperty("activities")[0].GetProperty("plan").GetProperty("steps");
            Assert.Equal(new[] { "task-1", "task-2" }, steps.EnumerateArray().Select(step => step.GetProperty("id").GetString()));
            Assert.Equal("{", await File.ReadAllTextAsync(Path.Combine(store.FullName, "4.json")));
            Assert.Equal(5, store.EnumerateFileSystemInfos().Count());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SuccessfulRootTaskResultsUpdateOneChecklistWithoutAcceptingUnrelatedResults()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-claude-task-checklist-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "claude-fixture"), """
                #!/bin/sh
                IFS= read -r initialize || exit 2
                printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}'
                IFS= read -r prompt || exit 3
                cat <<'NDJSON'
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_1","name":"TaskCreate","input":{"subject":"Requested Inspect"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_1","content":"Done."}]},"tool_use_result":{"task":{"id":"1","subject":"Inspect"}}}
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_2","name":"TaskCreate","input":{"subject":"Requested Implement"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_2","content":"Done."}]},"tool_use_result":{"task":{"id":"2","subject":"Implement"}}}
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_3","name":"TaskUpdate","input":{"taskId":"1","status":"in_progress"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e9","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_3","content":"Done."}]},"tool_use_result":{"success":true,"taskId":"1"}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_3","content":"Done."}]},"tool_use_result":{"success":true,"taskId":"1"}}
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_4","name":"TaskUpdate","input":{"taskId":"1","status":"completed","subject":"Must not appear"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_4","content":"Failed.","is_error":true}]},"tool_use_result":{"success":true,"taskId":"1"}}
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_use","id":"toolu_5","name":"TaskUpdate","input":{"taskId":"1","status":"completed","subject":"Inspected"}}]}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_5","content":"Done."}]},"tool_use_result":{"success":true,"taskId":"1"}}
                {"type":"user","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_5","content":"Repeated."}]},"tool_use_result":{"success":true,"taskId":"1"}}
                {"type":"result","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","result":"fixture done","is_error":false}
                NDJSON
                """);
            var request = new ProviderTurnRequest(root.FullName, "Update the checklist.",
                new("fixture", ProviderDriverKind.Claude, "fixture-model", "default"),
                RuntimeMode.ApprovalRequired, InteractionMode.Default, new(executable, [], new Dictionary<string, string>()));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var received = new List<ProviderStreamEvent>();
                await foreach (var item in new ClaudeCliDriver().ExecuteTurnAsync(request, deadline.Token))
                    received.Add(item);
                return received;
            });

            Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed && evt.Text == "fixture done");
            var plans = events.Where(evt => evt.Kind == ProviderStreamEventKind.PlanUpdated).Select(evt => evt.Plan!).ToArray();
            Assert.True(plans.Length == 4, "Successful Claude task results must update a single visible checklist.");
            Assert.Single(plans.Select(plan => plan.ItemId).Distinct());
            Assert.Equal(new ProviderPlanStep("Inspect", ProviderPlanStepStatus.Pending), Assert.Single(plans[0].Steps));
            Assert.Equal(new ProviderPlanStep("Inspect", ProviderPlanStepStatus.InProgress), plans[2].Steps[0]);
            Assert.Equal(new ProviderPlanStep("Inspected", ProviderPlanStepStatus.Completed), plans[3].Steps[0]);
            Assert.All(plans.Skip(1), plan => Assert.Equal(new ProviderPlanStep("Implement", ProviderPlanStepStatus.Pending), plan.Steps[1]));
            var rows = new List<TurnActivityItem>();
            foreach (var plan in plans) Assert.True(ProviderTurnPlanProjection.Apply(rows, plan, "fixture"));
            Assert.Same(plans[3], Assert.Single(rows).Plan);
        }
        finally { root.Delete(recursive: true); }
    }
}
