using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AuthoredStrikeProjectionTests
{
    [Fact]
    public void FrozenAuthoredPairsKeepPathsSingleTildesAndWrittenListNumbers()
    {
        const string raw = "Install as ~/a/x, then (~/b.md). ~one~ ~~two~~\n\n3. three\n5. five";
        var projection = Assert.IsType<AuthoredStrikeProjection>(AuthoredStrikeProjection.TryCreate(raw));
        Assert.Equal(raw.Replace("~~two~~", "two", StringComparison.Ordinal), projection.Display);
        var span = Assert.Single(projection.Strikes);
        Assert.Equal("~~two~~", projection.CopyRawRange(span.Start, span.End));
        Assert.Equal("w", projection.CopyRawRange(span.Start + 1, span.End - 1));
        Assert.Equal(raw, projection.CopyRawRange(0, projection.Display.Length));
    }

    [Fact]
    public void FindKeepsRawUtf16OccurrenceOffsetsAcrossCrlfAndAnExistingUrl()
    {
        const string raw = "🙂 ~~gone~~ https://example.invalid/file\r\n~~gone~~";
        var projection = Assert.IsType<AuthoredStrikeProjection>(AuthoredStrikeProjection.TryCreate(raw));
        var hits = ThreadFind.TranscriptHits("fixture", raw, "", [], [], [], [], [], text => text, "gone", default).ToArray();
        Assert.Equal([raw.IndexOf("gone", StringComparison.Ordinal), raw.LastIndexOf("gone", StringComparison.Ordinal)],
            hits.Select(hit => hit.Offset).ToArray());
        var start = projection.Display.IndexOf("https", StringComparison.Ordinal);
        Assert.True(projection.IsUnchangedRawLink(start, start + "https://example.invalid/file".Length, new("https://example.invalid/file")));
        Assert.Equal(raw, projection.CopyRawRange(0, projection.Display.Length));
        var withBlankTail = raw + new string('\n', 131_078);
        Assert.Empty(ThreadFind.TranscriptHits("fixture", withBlankTail, "", [], [], [], [], [],
            text => text, "~~gone~~", default));
        Assert.Equal(hits, ThreadFind.TranscriptHits("fixture", withBlankTail, "", [], [], [], [], [],
            text => text, "gone", default).ToArray());
    }

    [Fact]
    public void AnAddressAssembledOnlyByProjectionCannotBecomeClickable()
    {
        const string raw = "Run ~~https~~://example.invalid/path";
        var projection = Assert.IsType<AuthoredStrikeProjection>(AuthoredStrikeProjection.TryCreate(raw));
        var start = projection.Display.IndexOf("https", StringComparison.Ordinal);
        Assert.False(projection.IsUnchangedRawLink(start, projection.Display.Length, new("https://example.invalid/path")));
        Assert.Equal(raw, projection.CopyRawRange(0, projection.Display.Length));
    }
}
