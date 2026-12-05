using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderTurnPlanProjectionTests
{
    [Fact]
    public void CodexCompleteSnapshotsReplaceOneChecklistWithoutReorderingOtherActions()
    {
        const string firstJson = """
            {"threadId":"thread-a","turnId":"turn-a","explanation":null,"plan":[
              {"step":"Inspect package.json","status":"inProgress"},
              {"step":"Inspect tsconfig.json","status":"pending"},
              {"step":"Report completion","status":"pending"}]}
            """;
        const string finishedJson = """
            {"threadId":"thread-a","turnId":"turn-a","explanation":"Checked the config.","plan":[
              {"step":"Inspect package.json","status":"completed"},
              {"step":"Inspect tsconfig.json","status":"completed"},
              {"step":"Report completion","status":"completed"}]}
            """;
        var first = Assert.IsType<ProviderTurnPlan>(Parse("turn/plan/updated", firstJson));
        var finished = Assert.IsType<ProviderTurnPlan>(Parse("turn/plan/updated", finishedJson));
        Assert.Equal(ProviderTurnPlanKind.TodoList, first.Kind);
        Assert.Equal(3, first.Steps.Length);
        Assert.True(first.Steps[0].IsInProgress);
        Assert.True(first.Steps[1].IsPending);
        Assert.False(first.HasProposal);

        List<TurnActivityItem> rows = [new("read-file", ActivityKind.Tool, "Read", "", "before")];
        Assert.True(ProviderTurnPlanProjection.Apply(rows, first, "first"));
        rows.Add(new("late-test", ActivityKind.Command, "Test", "", "after"));
        Assert.True(ProviderTurnPlanProjection.Apply(rows, finished, "later"));
        Assert.False(ProviderTurnPlanProjection.Apply(rows, Parse("turn/plan/updated", finishedJson)!, "retry"));
        Assert.Equal(3, rows.Count);
        Assert.Equal("read-file", rows[0].Id);
        Assert.Equal("late-test", rows[2].Id);
        Assert.Equal("first", rows[1].Timestamp);
        Assert.All(rows[1].Plan!.Steps, step => Assert.True(step.IsCompleted));
        Assert.Equal("Checked the config.", rows[1].Plan!.Explanation);

        var clear = Assert.IsType<ProviderTurnPlan>(Parse("turn/plan/updated", """
            {"threadId":"thread-a","turnId":"turn-a","plan":[]}
            """));
        Assert.True(ProviderTurnPlanProjection.Apply(rows, clear, "clear"));
        Assert.False(rows[1].Plan!.HasSteps);
        Assert.Equal(3, rows.Count);
        Assert.False(ProviderTurnPlanProjection.Apply([], clear, "nothing to clear"));
    }

    [Fact]
    public void OnlyOwnedCompletedPlanItemProposesAndItsFirstCompletionIsAuthoritative()
    {
        const string proposal = """
            {"threadId":"thread-a","turnId":"turn-a","item":{"type":"plan","id":"item-proposal","text":"1. Review fixture.\n2. Update tests."}}
            """;
        Assert.Null(Parse("item/plan/delta", proposal));
        Assert.Null(Parse("item/started", proposal));
        Assert.Null(Parse("item/completed", proposal.Replace("\"plan\"", "\"agentMessage\"")));
        Assert.Null(Parse("item/completed", proposal.Replace("turn-a", "other-turn")));
        Assert.Null(Parse("item/completed", proposal.Replace("thread-a", "other-thread")));
        var plan = Assert.IsType<ProviderTurnPlan>(Parse("item/completed", proposal));
        Assert.Equal("item-proposal", plan.ItemId);
        Assert.Equal(ProviderTurnPlanKind.Proposal, plan.Kind);
        Assert.True(plan.HasProposal);
        Assert.Empty(plan.Steps);
        Assert.Equal("1. Review fixture.\n2. Update tests.", plan.ProposedMarkdown);
        List<TurnActivityItem> rows = [];
        Assert.True(ProviderTurnPlanProjection.Apply(rows, plan, "first"));
        Assert.False(ProviderTurnPlanProjection.Apply(rows, plan with { ProposedMarkdown = "conflicting replay" }, "later"));
        Assert.Equal(plan.ProposedMarkdown, Assert.Single(rows).Plan!.ProposedMarkdown);
        Assert.True(ProviderTurnPlanProjection.Apply(rows, plan with
        {
            ItemId = "new-proposal", ProposedMarkdown = "Updated proposal"
        }, "new"));
        Assert.Equal("Updated proposal", Assert.Single(rows).Plan!.ProposedMarkdown);
    }

    [Theory]
    [InlineData("""{"threadId":"thread-a","turnId":"turn-a","plan":[{"step":"try","status":"unknown"}]}""")]
    [InlineData("""{"threadId":"thread-a","turnId":"turn-a","plan":[{"step":"   ","status":"pending"}]}""")]
    [InlineData("""{"threadId":"thread-a","turnId":"turn-a","plan":[null]}""")]
    [InlineData("""{"threadId":"thread-a","turnId":"turn-a","explanation":{},"plan":[]}""")]
    [InlineData("""{"threadId":"thread-a","turnId":"turn-a","plan":null}""")]
    public void InvalidChecklistCannotPartiallyReplacePreviousSnapshot(string json) =>
        Assert.Null(Parse("turn/plan/updated", json));

    [Fact]
    public void OversizedPlanAndOversizedProposalAreIgnoredAndUnknownOwnerDoesNotAcquireThem()
    {
        var invalid = JsonSerializer.Serialize(new
        {
            threadId = "thread-a", turnId = "turn-a",
            plan = Enumerable.Range(0, ProviderTurnPlanProjection.MaximumSteps + 1).Select(index => new
            {
                step = "step " + index.ToString(System.Globalization.CultureInfo.InvariantCulture), status = "pending"
            }).ToArray()
        });
        Assert.Null(Parse("turn/plan/updated", invalid));
        var tooLong = JsonSerializer.Serialize(new
        {
            threadId = "thread-a", turnId = "turn-a",
            item = new { type = "plan", id = "proposal", text = new string('a', ProviderTurnPlanProjection.MaximumProposalCharacters + 1) }
        });
        Assert.Null(Parse("item/completed", tooLong));
        using var document = JsonDocument.Parse("""{"threadId":"thread-a","turnId":"turn-a","plan":[]}""");
        Assert.False(ProviderTurnPlanProjection.TryParseCodex("turn/plan/updated", document.RootElement, "thread-a", null, out _));
    }

    [Fact]
    public void StructuredChecklistRoundTripsThroughTheSourceGeneratedTimelineContext()
    {
        var plan = Assert.IsType<ProviderTurnPlan>(Parse("turn/plan/updated", """
            {"threadId":"thread-a","turnId":"turn-a","explanation":"Review details","plan":[{"step":"Read","status":"inProgress"}]}
            """));
        List<TurnActivityItem> rows = [];
        Assert.True(ProviderTurnPlanProjection.Apply(rows, plan, "now"));
        var json = JsonSerializer.Serialize(Assert.Single(rows), LiberCodeJsonContext.Default.TurnActivityItem);
        var decoded = JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.TurnActivityItem);
        Assert.Equal(ActivityKind.Plan, decoded!.Kind);
        Assert.True(decoded.Plan!.HasExplanation);
        Assert.Equal(new("Read", ProviderPlanStepStatus.InProgress), Assert.Single(decoded.Plan!.Steps));
    }

    private static ProviderTurnPlan? Parse(string method, string json)
    {
        using var document = JsonDocument.Parse(json);
        return ProviderTurnPlanProjection.TryParseCodex(method, document.RootElement, "thread-a", "turn-a", out var plan)
            ? plan : null;
    }
}
