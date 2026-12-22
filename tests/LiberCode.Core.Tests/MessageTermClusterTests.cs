using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class MessageTermClusterTests(ITestOutputHelper log)
{
    private static readonly ModelSelection Model = new("local", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void FrozenLaterClusterAndNearRankingUseActualMessageProjection()
    {
        // Frozen packages/shared/src/paletteSearch.test.ts:615 — the later
        // cluster must determine the visible snippet, and near beats far.
        var apart = $"The lakebed app. {string.Concat(Enumerable.Repeat("Notes. ", 30))}Lakebed page perf is slow";
        var thread = Thread("cluster", apart, DateTimeOffset.UnixEpoch);
        var query = new ThreadSearchQuery("lakebed perf");
        var sidebar = Assert.Single(query.FindMessages(thread));
        Assert.Contains("The lakebed app", sidebar.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("perf", sidebar.Snippet, StringComparison.Ordinal);
        var projected = Assert.Single(query.RankPaletteMessages([thread]));
        Assert.Same(thread, projected.Thread);
        var hit = projected.Hit;
        Assert.Equal("cluster-turn", hit.TurnId);
        Assert.True(hit.IsUser);
        Assert.Null(hit.AttachmentIndex);
        Assert.Null(hit.RankedPlainOccurrence);
        Assert.Equal(apart, thread.Turns.Single().UserMessage);

        const string nearText = "dev notes: vp is slow, run it";
        var farText = $"run the tests. {string.Concat(Enumerable.Repeat("More notes. ", 10))}Then dev mode, then vp";
        var near = Thread("near", nearText, DateTimeOffset.UnixEpoch);
        var far = Thread("far", farText, DateTimeOffset.UnixEpoch.AddDays(1));
        var ranking = new ThreadSearchQuery("vp run dev").RankPaletteMessages([far, near]);
        Assert.Equal(2, ranking.Count);
        Assert.Contains(ranking, result => ReferenceEquals(result.Thread, near) && result.Hit.IsUser);
        Assert.Contains(ranking, result => ReferenceEquals(result.Thread, far) && result.Hit.IsUser);
        Assert.All(ranking, result =>
        {
            Assert.Null(result.Hit.AttachmentIndex);
            Assert.Null(result.Hit.RankedPlainOccurrence);
        });
        Assert.Equal(nearText, near.Turns.Single().UserMessage);
        Assert.Equal(farText, far.Turns.Single().UserMessage);
        log.WriteLine("native message cluster preflight: exact palette later-cluster and both near/far user hits, default sidebar snippet and original source intact");

        var laterClusterShown = hit.Snippet.Contains("Lakebed page perf", StringComparison.Ordinal) &&
            !hit.Snippet.Contains("The lakebed app", StringComparison.Ordinal);
        var nearRanksFirst = ReferenceEquals(ranking[0].Thread, near) && ranking[0].Hit.Quality > ranking[1].Hit.Quality;
        if (!laterClusterShown && hit.Snippet.Contains("The lakebed app", StringComparison.Ordinal) &&
            !hit.Snippet.Contains("perf", StringComparison.Ordinal) && ReferenceEquals(ranking[0].Thread, far) &&
            ranking[0].Hit.Quality == ranking[1].Hit.Quality)
            log.WriteLine("native message cluster old outcome: snippet starts at early lakebed without perf; equally scored newer far hit outranks near");
        Assert.True(laterClusterShown && nearRanksFirst,
            "native message cluster red: actual snippet must use shortest qualified lakebed/perf span and nearby vp/run/dev must outrank far apart");
        log.WriteLine("native message cluster accepted: later qualified snippet and near ranking win without changing original source");
    }

    [Fact]
    public void FrozenDistantShortFilterAndInteriorShortTokenRemainQualifiedWithoutHidingLongHit()
    {
        var distant = $"to {string.Concat(Enumerable.Repeat("padding ", 40))}deploy";
        var thread = Thread("distant", distant, DateTimeOffset.UnixEpoch);
        var query = new ThreadSearchQuery("to deploy");
        var sidebar = Assert.Single(query.FindMessages(thread));
        Assert.Contains("to padding", sidebar.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("deploy", sidebar.Snippet, StringComparison.Ordinal);
        var projected = Assert.Single(query.RankPaletteMessages([thread])).Hit;
        Assert.Contains("deploy", projected.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("to padding", projected.Snippet, StringComparison.Ordinal);
        Assert.Null(projected.RankedPlainOccurrence);
        Assert.Equal(distant, thread.Turns.Single().UserMessage);

        var prefix = $"fix {string.Concat(Enumerable.Repeat("unrelated words ", 40))}prefix has CI";
        var exact = Thread("prefix", prefix, DateTimeOffset.UnixEpoch);
        var protectedHit = Assert.Single(new ThreadSearchQuery("fix ci").RankPaletteMessages([exact])).Hit;
        Assert.StartsWith("fix ", protectedHit.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("prefix has CI", protectedHit.Snippet, StringComparison.Ordinal);
        Assert.Null(protectedHit.RankedPlainOccurrence);
        Assert.Equal(prefix, exact.Turns.Single().UserMessage);
        Assert.Empty(new ThreadSearchQuery("fix ci").RankPaletteMessages(
            [Thread("interior-only", "prefix has CI", DateTimeOffset.UnixEpoch)]));
    }

    private static ThreadRecord Thread(string id, string prompt, DateTimeOffset activity) =>
        new(id, "project", "Fixture", "F", "Search fixture", "Local", ThreadStatus.Completed,
            "", Model, RuntimeMode.Auto, InteractionMode.Default, false, false, [Model.Driver],
            [new ChatTurnRecord(id + "-turn", prompt, "", "", "", "", "", [], [])])
            { LastActivityAt = activity };
}
