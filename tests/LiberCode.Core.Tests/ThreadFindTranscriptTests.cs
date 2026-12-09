using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

using Xunit;
namespace LiberCode.Core.Tests;

public sealed class ThreadFindTranscriptTests
{
    [Theory]
    [InlineData("Deploy the Deployment", "deploy", new[] { 0, 11 })]
    [InlineData("aaaa", "aa", new[] { 0, 2 })]
    [InlineData("İİİ needle", "needle", new[] { 4 })]
    [InlineData("Add \"use client\" at the top", "“use client”", new[] { 4 })]
    [InlineData("Add “use client” at the top", "\"use client\"", new[] { 4 })]
    [InlineData("🙂İİ Needle", "needle", new[] { 5 })]
    [InlineData("İiI", "i", new[] { 0, 1, 2 })]
    public void FindMatchesQuoteFormsWithoutOverlapsOrShiftingVisibleOffsets(string text, string query, int[] expected)
    {
        Assert.Equal(expected, ThreadFind.Occurrences(text, query));
        Assert.Equal(expected.Select(offset => (offset, query.Length)), ThreadFind.LayoutOccurrences(text, query, null));
        Assert.Equal(expected, Scan(query, user: text).Select(hit => hit.Offset));
    }

    [Fact]
    public void SearchUsesVisibleTranscriptOrderAndExactSourceIndices()
    {
        var activities = new TurnActivityItem[]
        {
            new("private", ActivityKind.Command, "needle", "needle", "time", CommandOutput: "needle"),
            new("plan", ActivityKind.Plan, "", "", "time", Plan:
                new(ProviderTurnPlanKind.Proposal, "plan", "", [], "# needle\nneedle")),
            new("todo", ActivityKind.Plan, "", "", "time", Plan:
                new(ProviderTurnPlanKind.TodoList, "todo", "needle", [new("needle", ProviderPlanStepStatus.Pending)], "")),
            new("reason", ActivityKind.Reasoning, "needle", "needle", "time")
        };
        var results = Scan("needle",
            progress: [new(1, "**needle**", "a"), new(2, "  ", "b"), new(3, "second needle", "c")],
            activities: activities, attachments: [new("other.png", "image/png", "needle"), new("needle needle.png", "private needle", "path")],
            user: "user needle", assistant: "**needle** [visible](https://example.test/needle)", followUps: ["other", "needle"]);
        Assert.Collection(results,
            hit => { Assert.Equal(1, hit.AttachmentIndex); Assert.True(hit.IsUser); },
            hit => { Assert.True(hit.IsUser); Assert.Equal(5, hit.Offset); Assert.Null(hit.NativeSteerIndex); },
            hit => { Assert.True(hit.IsUser); Assert.Equal(1, hit.NativeSteerIndex); },
            hit => { Assert.Equal(0, hit.ProgressIndex); Assert.Equal(0, hit.Offset); },
            hit => { Assert.Equal(1, hit.PlanActivityIndex); Assert.True(hit.IsPlanTitle); Assert.Equal(0, hit.Offset); },
            hit => { Assert.Equal(1, hit.PlanActivityIndex); Assert.False(hit.IsPlanTitle); Assert.Equal(0, hit.Offset); Assert.Equal(0, hit.Occurrence); },
            hit => { Assert.Equal(2, hit.ProgressIndex); Assert.Equal(7, hit.Offset); },
            hit => { Assert.Null(hit.ProgressIndex); Assert.Null(hit.PlanActivityIndex); Assert.Equal(0, hit.Offset); });
        Assert.All(results, hit => Assert.Equal("thread-turn", hit.TurnId));
    }

    [Fact]
    public void DoNotMatchAssistantLinkTargetsOrMetadataButProposalIsLiteral()
    {
        const string metadata = "secret-target";
        var results = Scan(metadata, assistant: $"[Friendly](https://example.test/{metadata})",
            activities: [new("p", ActivityKind.Plan, metadata, metadata, metadata, Plan:
                new(ProviderTurnPlanKind.Proposal, metadata, "", [], $"[Friendly](https://example.test/{metadata})"))],
            attachments: [new("report", metadata, metadata)]);
        Assert.Equal(0, Assert.Single(results).PlanActivityIndex);
    }

    [Fact]
    public void ProposalSelectionStaysWithItsSourceWhenEarlierWorkIsInserted()
    {
        var proposal = new TurnActivityItem("plan-42", ActivityKind.Plan, "", "", "time", Plan:
            new(ProviderTurnPlanKind.Proposal, "plan-42", "", [], "needle"));
        var before = Assert.Single(Scan("needle", activities: [proposal]));
        var after = Assert.Single(Scan("needle", activities:
            [new("other", ActivityKind.Command, "", "", "time"), proposal]));
        Assert.NotEqual(before.PlanActivityIndex, after.PlanActivityIndex);
        Assert.True(before.MatchesSameVisibleOccurrence(after));
        Assert.False(before.MatchesSameVisibleOccurrence(after with { PlanItemId = "unrelated" }));
    }

    [Fact]
    public void CancellationIsCheckedBetweenIndividualMatchesOfOneLongBlock()
    {
        using var source = new CancellationTokenSource();
        using var yields = ThreadFind.TranscriptHits("turn", new string('a', 10_000), "", [], [], [], [], [],
            markdown => markdown, "a", source.Token).GetEnumerator();
        Assert.True(yields.MoveNext());
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => yields.MoveNext());
    }

    private static ThreadFindHit[] Scan(string query, IReadOnlyList<TurnProgressMessage>? progress = null,
        IReadOnlyList<TurnActivityItem>? activities = null, IReadOnlyList<MessageAttachment>? attachments = null,
        string user = "", string assistant = "", IReadOnlyList<string>? followUps = null) =>
        ThreadFind.TranscriptHits("thread-turn", user, assistant, progress ?? [], activities ?? [], [], attachments ?? [],
            followUps ?? [], markdown => markdown, query, CancellationToken.None).ToArray();
}
