using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ThreadFindUnicodeBoundaryTests
{
    [Fact]
    public void AFindResultNeverBisectsAVisibleSupplementaryCodePoint()
    {
        const string cat = "🐱";
        var high = cat[..1];
        var low = cat[1..];
        Assert.Empty(ThreadFind.Occurrences("a🐱b", high));
        Assert.Empty(ThreadFind.Occurrences("a🐱b", low));
        Assert.Empty(ThreadFind.Occurrences("a🐱b", "a" + high));
        Assert.Empty(ThreadFind.Occurrences("a🐱b", low + "b"));
        Assert.Equal([1], ThreadFind.Occurrences("a🐱b", cat));
        Assert.Equal([3], ThreadFind.Occurrences(cat + " " + low, low));
    }

    [Fact]
    public void RegisteredFileLabelHasExactVisibleOffsetsWithoutLeakingItsDestination()
    {
        const string file = "/synthetic-fixture/notes.ts";
        const string markdown = "A🐱 [description](/synthetic-fixture/notes.ts#L42-L64).";
        IReadOnlyList<InlineFileReference> files = [new("📁 notes.ts", file, null, "", "TS")];
        const string label = "📁 notes.ts:42-L64";
        Assert.Equal([$"A🐱 {label}."], ThreadFind.VisibleMarkdownBlocks(markdown, files).ToArray());
        var hit = Assert.Single(Search("🐱 📁"));
        Assert.Equal(1, hit.Offset);
        Assert.Empty(Search("/synthetic-fixture"));
        Assert.Empty(Search("description"));

        const string layout = "A🐱 \uFFFC.";
        IReadOnlyList<(int Offset, string Label)> inline = [(4, label)];
        Assert.Equal([(1, 4)], ThreadFind.LayoutOccurrences(layout, "🐱 📁", inline));
        Assert.Equal([(4, 1)], ThreadFind.LayoutOccurrences(layout, "📁 notes.ts", inline));
        Assert.Empty(ThreadFind.LayoutOccurrences(layout, label[..1], inline));

        ThreadFindHit[] Search(string query) => ThreadFind.TranscriptHits("fixture", "", markdown, [], [],
            files, [], [], text => text, query, default).ToArray();
    }
}
