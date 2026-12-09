using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ThreadFindTextTests
{
    // Pinned T3 packages/shared/src/threadFindText.test.ts:143 (first case, :104–109).
    [Fact]
    public void MatchesAcrossVisibleBoldAndStrikeWithAdjacentChineseText()
    {
        const string markdown = "**已返回总部工作。**据美联社报道 and ~~删除。~~后续";
        const string displayed = "已返回总部工作。据美联社报道 and 删除。后续";
        Assert.Equal([displayed], ThreadFind.VisibleMarkdownBlocks(markdown).ToArray());
        Assert.Single(Search(markdown, displayed));
        Assert.Empty(Search(markdown, "~~删除。~~"));
    }

    [Fact]
    public void DoesNotInterpretInlineMarkersInsideInertTagsOrCode()
    {
        const string inert = "<Button\nvariant=\"[literal](https://example.invalid/) ~~literal~~\">";
        const string code = "~~not struck~~ [literal](https://literal.invalid/)";
        var blocks = ThreadFind.VisibleMarkdownBlocks($"Fix {inert} then `{code}`.").ToArray();
        Assert.Equal([$"Fix {inert} then {code}."], blocks);
        Assert.Single(Search($"Fix {inert}", "https://example.invalid"));
        Assert.Empty(Search("[Visible](https://hidden.invalid)", "https://hidden.invalid"));
    }

    [Fact]
    public void UsesRegisteredFileChipButNeverIndexesItsHiddenDestination()
    {
        IReadOnlyList<InlineFileReference> files = [new("notes.ts", "/local-fixture/notes.ts", null, "", "TS")];
        const string text = "[description](/local-fixture/notes.ts#L42-L64)";
        Assert.Equal(["notes.ts:42-L64"], ThreadFind.VisibleMarkdownBlocks(text, files).ToArray());
        Assert.Single(Search(text, "notes.ts:42-L64", files));
        Assert.Empty(Search(text, "/local-fixture", files));
    }

    private static ThreadFindHit[] Search(string text, string query, IReadOnlyList<InlineFileReference>? files = null) =>
        ThreadFind.TranscriptHits("turn", "", text, [], [], files ?? [], [], [], static x => x, query, default).ToArray();
}
