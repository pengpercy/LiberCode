using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MessageTermClusterBoundaryTests
{
    private static readonly ModelSelection Model = new("local", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void NearWeakerTierCannotOutrankFarWholeTermsAndSidebarQualityStaysOriginal()
    {
        var query = new ThreadSearchQuery("mode deploy");
        var nearPrefix = Thread("near-prefix", "model now deploy", DateTimeOffset.UnixEpoch.AddDays(1));
        var farWhole = Thread("far-whole", $"mode {string.Concat(Enumerable.Repeat("padding ", 40))} deploy", DateTimeOffset.UnixEpoch);
        Assert.Equal(2, Assert.Single(query.FindMessages(nearPrefix)).Quality);
        Assert.Equal(3, Assert.Single(query.FindMessages(farWhole)).Quality);
        var ranked = query.RankPaletteMessages([nearPrefix, farWhole]);
        Assert.Same(farWhole, ranked[0].Thread);
        Assert.True(ranked[0].Hit.Quality > ranked[1].Hit.Quality);
    }

    [Fact]
    public void LaterInteriorOccurrenceNeverStealsAnEarlierQualifiedWholeWord()
    {
        var text = $"rust {string.Concat(Enumerable.Repeat("unrelated ", 40))}we trust the build";
        var query = new ThreadSearchQuery("rust build");
        var thread = Thread("eligible", text, DateTimeOffset.UnixEpoch);
        var sidebar = Assert.Single(query.FindMessages(thread));
        var hit = Assert.Single(query.RankPaletteMessages([thread])).Hit;
        Assert.Equal(sidebar.Snippet, hit.Snippet);
        Assert.StartsWith("rust ", hit.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("trust the build", hit.Snippet, StringComparison.Ordinal);
        Assert.Null(hit.RankedPlainOccurrence);
    }

    [Fact]
    public void WrittenTogetherStillRanksAboveNearAndShortFilterAloneAddsNoBonus()
    {
        var phrase = Thread("phrase", "vp run dev", DateTimeOffset.UnixEpoch);
        var near = Thread("near", "dev notes: vp is slow, run it", DateTimeOffset.UnixEpoch.AddDays(1));
        var ranked = new ThreadSearchQuery("vp run dev").RankPaletteMessages([near, phrase]);
        Assert.Same(phrase, ranked[0].Thread);
        Assert.True(ranked[0].Hit.Quality > ranked[1].Hit.Quality);

        var shortNear = Thread("short-near", "to slowly deploy", DateTimeOffset.UnixEpoch);
        var shortFar = Thread("short-far", $"to {string.Concat(Enumerable.Repeat("padding ", 40))}deploy", DateTimeOffset.UnixEpoch.AddDays(1));
        var qualified = new ThreadSearchQuery("to deploy").RankPaletteMessages([shortNear, shortFar]);
        Assert.Same(shortFar, qualified[0].Thread);
        Assert.Equal(qualified[0].Hit.Quality, qualified[1].Hit.Quality);
    }

    [Fact]
    public void HighlyRepetitiveSearchRemainsQualifiedWithBoundedSnippetAndNoRawMapping()
    {
        var text = string.Concat(Enumerable.Repeat("mode ", 10_000)) + "deploy";
        var query = new ThreadSearchQuery("mode deploy");
        // Separate the final terms so this exercises the nonphrase path.
        text = text.Replace("mode deploy", "mode and deploy", StringComparison.Ordinal);
        var thread = Thread("repetitive", text, DateTimeOffset.UnixEpoch);
        var sidebar = Assert.Single(query.FindMessages(thread));
        var hit = Assert.Single(query.RankPaletteMessages([thread])).Hit;
        Assert.Equal(3, sidebar.Quality);
        Assert.Equal(sidebar.Quality * 2, hit.Quality);
        Assert.Equal(sidebar.Snippet, hit.Snippet);
        Assert.Contains("mode", hit.Snippet, StringComparison.Ordinal);
        Assert.DoesNotContain("deploy", hit.Snippet, StringComparison.Ordinal);
        Assert.InRange(hit.Snippet.Length, 1, 240);
        Assert.Null(hit.RankedPlainOccurrence);
        Assert.Equal(text, thread.Turns.Single().UserMessage);
        Assert.Throws<OperationCanceledException>(() =>
            query.FindMessages(thread, new CancellationToken(true)).ToArray());
    }

    private static ThreadRecord Thread(string id, string text, DateTimeOffset activity) =>
        new(id, "project", "Fixture", "F", "Search fixture", "Local", ThreadStatus.Completed,
            "", Model, RuntimeMode.Auto, InteractionMode.Default, false, false, [Model.Driver],
            [new ChatTurnRecord(id + "-turn", text, "", "", "", "", "", [], [])])
            { LastActivityAt = activity };
}
