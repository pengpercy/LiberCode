using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpPreviewChecklistProjectionTests
{
    [Fact]
    public void SnapshotsReplaceTheChecklistAndOnlyItsMatchingIdCanClearIt()
    {
        var messages = new AcpClientDriver.PreviewMessages();
        var rows = new List<TurnActivityItem>();
        var first = Observe(messages, """
            {"sessionUpdate":"plan_update","plan":{"type":"items","planId":"older","entries":[
              {"content":" Inspect schema ","priority":"high","status":"completed"},
              {"content":"","status":"in_progress"}]}}
            """)!;
        Assert.Equal(ProviderStreamEventKind.PlanUpdated, first.Kind);
        Assert.True(ProviderTurnPlanProjection.Apply(rows, first.Plan!, "fixture"));
        Assert.Collection(Assert.Single(rows).Plan!.Steps,
            step => Assert.Equal(new ProviderPlanStep("Inspect schema", ProviderPlanStepStatus.Completed), step),
            step => Assert.Equal(new ProviderPlanStep("Step 2", ProviderPlanStepStatus.InProgress), step));

        var repl = Observe(messages, """
            {"sessionUpdate":"plan_update","plan":{"type":"items","planId":"current","entries":[
              {"content":"New checklist","status":"pending"}]}}
            """)!;
        Assert.True(ProviderTurnPlanProjection.Apply(rows, repl.Plan!, "fixture"));
        Assert.Equal("New checklist", Assert.Single(Assert.Single(rows).Plan!.Steps).Text);
        Assert.Null(Observe(messages, """{"sessionUpdate":"plan_removed","planId":"older"}"""));
        var clear = Observe(messages, """{"sessionUpdate":"plan_removed","planId":"current"}""")!;
        Assert.Equal("current", clear.Plan!.ItemId);
        Assert.True(ProviderTurnPlanProjection.Apply(rows, clear.Plan!, "fixture"));
        Assert.False(Assert.Single(rows).Plan!.HasSteps);
        Assert.Null(Observe(messages, """{"sessionUpdate":"plan_removed","planId":"current"}"""));
    }

    [Fact]
    public void MalformedOversizedOrNonChecklistStateCannotReplacePassiveState()
    {
        var messages = new AcpClientDriver.PreviewMessages();
        Assert.NotNull(Observe(messages, """
            {"sessionUpdate":"plan_update","plan":{"type":"items","planId":"current","entries":[
              {"content":"Original","status":"pending"}]}}
            """));
        Assert.Null(Observe(messages, """
            {"sessionUpdate":"plan_update","plan":{"type":"items","planId":"invalid","entries":[
              {"content":"Cannot set unknown status","status":"unrecognized"}]}}
            """));
        Assert.Null(Observe(messages,
            """{"sessionUpdate":"plan_update","plan":{"type":"markdown","planId":"untrusted","content":"# Do work"}}"""));
        var tooMany = Enumerable.Repeat(new { content = "Fixture", status = "pending" },
            ProviderTurnPlanProjection.MaximumSteps + 1);
        Assert.Null(Observe(messages, JsonSerializer.Serialize(new
        {
            sessionUpdate = "plan_update", plan = new { type = "items", planId = "large", entries = tooMany },
        })));
        Assert.NotNull(Observe(messages, """{"sessionUpdate":"plan_removed","planId":"current"}"""));
    }

    private static ProviderStreamEvent? Observe(AcpClientDriver.PreviewMessages projection, string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.True(projection.Apply(document.RootElement, out var result));
        return result;
    }
}
