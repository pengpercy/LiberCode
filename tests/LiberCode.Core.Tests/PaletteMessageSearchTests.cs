using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PaletteMessageSearchTests
{
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void OneUserQuestionOutranksTwoAssistantMentionsAtEqualQuality()
    {
        // Frozen packages/shared/src/paletteSearch.test.ts:506.
        var user = Thread("user-asked", "Search notes", Turn("asked", "How does search work?", ""));
        var agent = Thread("agent-chatty", "Codebase tour", Turn("a", "", "Search here"), Turn("b", "", "Search again"));
        var matches = new ThreadSearchQuery("search").RankPaletteMessages([agent, user]);

        Assert.Collection(matches,
            first =>
            {
                Assert.Same(user, first.Thread);
                Assert.True(first.Hit.IsUser);
                Assert.Equal("asked", first.Hit.TurnId);
            },
            second =>
            {
                Assert.Same(agent, second.Thread);
                Assert.False(second.Hit.IsUser);
                Assert.Equal("b", second.Hit.TurnId);
            });
    }

    [Fact]
    public void PrefersTheNewestEqualUserHitButDoesNotPromoteAWeakMatchOverAWholeWord()
    {
        var mixed = Thread("mixed", "One", Turn("earlier", "Searching here", ""),
            Turn("later", "Searching again", "Searching again"));
        var exact = Thread("exact", "Two", Turn("answer", "", "Search here"));
        var matches = new ThreadSearchQuery("search").RankPaletteMessages([mixed, exact]);
        Assert.Equal(["answer", "later"], matches.Select(hit => hit.Hit.TurnId));
        Assert.True(matches[1].Hit.IsUser);
    }

    [Fact]
    public void ExcludesHiddenTargetsAndWakePromptsAndBoundsOneQuery()
    {
        var hidden = Thread("private", "Fixture", Turn("inert", "search", "[form](https://example.invalid/search)") with
        {
            Execution = new TurnExecutionInfo(Model, null, null, IsAgentWake: true)
        });
        var query = new ThreadSearchQuery("search");
        Assert.Empty(query.RankPaletteMessages([hidden]));
        var candidates = Enumerable.Range(0, 60).Select(i =>
            Thread($"t{i}", "Result", Turn("a", "search", ""))).ToArray();
        Assert.Equal(50, query.RankPaletteMessages(candidates).Count);
        Assert.Empty(new ThreadSearchQuery("se").RankPaletteMessages(candidates));
        Assert.Throws<OperationCanceledException>(() => query.RankPaletteMessages(candidates, new CancellationToken(true)));
    }

    private static ChatTurnRecord Turn(string id, string prompt, string reply) =>
        new(id, prompt, reply, "", "", "", "", [], []);

    private static ThreadRecord Thread(string id, string title, params ChatTurnRecord[] turns) =>
        new(id, "project", "Fixture", "F", title, "Local", ThreadStatus.Completed, "", Model,
            RuntimeMode.Auto, InteractionMode.Default, false, false, [Model.Driver], turns)
            { LastActivityAt = DateTimeOffset.UnixEpoch };
}
