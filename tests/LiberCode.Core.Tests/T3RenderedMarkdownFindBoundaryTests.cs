using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RenderedMarkdownFindBoundaryTests
{
    // The independent file inspector is not a Markdown viewer. This exercises
    // the equivalent navigation mechanics only for native transcript Markdown.
    [Fact]
    public void TranscriptMarkdownNavigationSkipsEmptyBlocksAndWrapsFromDistantOccurrence()
    {
        const string first = "**needle** needle";
        const string empty = "Ordinary prose without the search term.";
        var final = string.Join(' ', Enumerable.Repeat("needle", 3_000));
        var source = string.Join("\n\n", first, empty, final);
        var hits = ThreadFind.TranscriptHits("fixture", "", source, [], [], [], [], [],
            text => text, "needle", CancellationToken.None).ToArray();

        Assert.Equal(3_002, hits.Length);
        var finalOffset = "needle needle".Length + empty.Length + 2;
        Assert.Equal(finalOffset, hits[2].Offset);
        Assert.Equal(finalOffset + (3_000 - 1) * "needle ".Length, hits[^1].Offset);
        Assert.Equal(hits[2], hits[ThreadFindFeedback.Step(1, hits.Length, 1)]);
        Assert.Equal(hits[0], hits[ThreadFindFeedback.Step(1, hits.Length, -1)]);
        Assert.Equal(hits[^1], hits[ThreadFindFeedback.Step(0, hits.Length, -1)]);
        Assert.Equal(hits[0], hits[ThreadFindFeedback.Step(hits.Length - 1, hits.Length, 1)]);
    }
}
