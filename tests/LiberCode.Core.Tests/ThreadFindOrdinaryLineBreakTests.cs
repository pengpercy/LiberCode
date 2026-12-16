using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadFindOrdinaryLineBreakTests
{
    [Fact]
    public void AuthoredPlainTextKeepsExactRawRangesAcrossLineBreaks()
    {
        const string authored = "first\r\nneedle";
        Assert.Equal(0, Assert.Single(Hits(authored, "", "first needle")).Offset);
        Assert.Equal(7, Assert.Single(Hits(authored, "", "needle")).Offset);
        Assert.Equal((0, 13), Assert.Single(ThreadFind.LayoutOccurrences(authored, "first needle", null, ordinaryProse: true)));
        Assert.Equal((7, 6), Assert.Single(ThreadFind.LayoutOccurrences(authored, "needle", null, ordinaryProse: true)));
        Assert.Empty(ThreadFind.LayoutOccurrences(authored, "first needle", null));
        Assert.Empty(Hits("", "```text\nfirst\nneedle\n```", "first needle"));
        Assert.Empty(Hits("", "first\n\nneedle", "first needle"));
        Assert.Empty(Hits("first", "needle", "first needle"));
        Assert.Empty(Hits("first\rneedle", "", "first needle"));
        Assert.Equal((0, 12), Assert.Single(ThreadFind.LayoutOccurrences("first\nneedle", "first needle", null, ordinaryProse: true)));
        const string supplementary = "\U0001f642\r\nneedle";
        Assert.Equal((0, 10), Assert.Single(ThreadFind.LayoutOccurrences(supplementary, "\U0001f642 needle", null, ordinaryProse: true)));
        Assert.Empty(ThreadFind.LayoutOccurrences(supplementary, "\ude42 needle", null, ordinaryProse: true));

        static ThreadFindHit[] Hits(string user, string assistant, string query) =>
            ThreadFind.TranscriptHits("turn", user, assistant, [], [], [], [], [], static text => text,
                query, CancellationToken.None).ToArray();
    }
}
