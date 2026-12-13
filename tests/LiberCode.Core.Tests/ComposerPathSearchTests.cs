using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerPathSearchTests
{
    [Fact]
    public async Task SingleBoundedLookupPreservesTheNormalizedTargetAndQuery()
    {
        // Frozen queries.filesystem.test.ts:102–116. The callback sees the
        // actual request and searches only the supplied authorized names.
        var requests = new List<ComposerPathSearch.Request>();
        var target = new ComposerPathSearch.Target("test-environment", "/repo", " src ");
        var search = new ComposerPathSearch(target, request =>
        {
            requests.Add(request);
            return Task.FromResult(ComposerPathSearch.Match(request.Input, ["src/index.ts"], CancellationToken.None));
        });
        Assert.Equal(new ComposerPathSearch.Request("test-environment", new("/repo", "src", 80)), Assert.Single(requests));
        Assert.Equal(target with { Query = "src" }, search.SearchedTarget);
        Assert.Equal("src", search.SearchedQuery);
        Assert.False(search.IsPending);
        Assert.Equal(["src/index.ts"], await search.Results);
    }

    [Fact]
    public async Task BoundedPrefixNeverReplacesTheFullSearchIdentity()
    {
        var sharedPrefix = new string('a', 255);
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var target = new ComposerPathSearch.Target("local", "/repo", sharedPrefix + "🚀tail");
        var search = new ComposerPathSearch(target, request =>
        {
            Assert.Equal(sharedPrefix, request.Input.Query);
            return pending.Task;
        });
        Assert.True(search.IsPending);
        Assert.Equal(target, search.SearchedTarget);
        pending.SetResult([]);
        Assert.Empty(await search.Results);
        Assert.False(search.IsPending);
        Assert.Equal(target.Query, search.SearchedQuery);
    }

    [Fact]
    public void LaterShorterBasenamesWinWithoutReorderingEqualMatches()
    {
        var early = Enumerable.Range(0, 95).Select(i => $"src/{i:D3}.ts").ToArray();
        string[] paths = [.. early, "a/SRC-long-name.cs", "src", "z/src", "b/src", "none.ts"];
        var found = ComposerPathSearch.Match(new("/repo", "src", 80), paths, CancellationToken.None);
        Assert.Equal(new[] { "src", "z/src", "b/src", "a/SRC-long-name.cs" }.Concat(early.Take(76)), found);
        Assert.Equal(["src/009.ts"], ComposerPathSearch.Match(new("/repo", @"src\009", 80), paths, CancellationToken.None));
    }

    [Fact]
    public void EmptyQueryAllowsAllNamesWithinTheSameBoundAndCancellationStopsMatching()
    {
        var names = Enumerable.Range(0, 20000).Select(i => $"file-{i:D5}.ts").ToArray();
        var input = new ComposerPathSearch.Input("/repo", "", 80);
        Assert.Equal(names.Take(80), ComposerPathSearch.Match(input, names, CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => ComposerPathSearch.Match(input, names, new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ComposerPathSearch.Match(input with { Limit = 81 }, names, CancellationToken.None));
    }
}
