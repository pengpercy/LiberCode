using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Nearby native visible-text behavior only, not speech synthesis or speech alignment.</summary>
public sealed class T3ReadAloudVisibleTranscriptTests
{
    [Fact]
    public void ProseAndIdentifiersAreSearchableWithoutLabeledLinkTargetsButVisibleCodeRemains()
    {
        // Frozen packages/shared/src/readAloud.test.ts:16; native Find intentionally includes selectable code.
        const string text = "# Findings\n\nUse **readAloud** and `message.id`. [Details](https://example.com/private).\n\n```ts\nsecret();\n```\n\nDone.";
        Assert.Equal(["Findings", "Use readAloud and message.id. Details.", "secret();", "Done."],
            ThreadFind.VisibleMarkdownBlocks(text));
        Assert.Empty(Find(text, "example.com/private"));
        Assert.Single(Find(text, "secret();"));
    }

    [Fact]
    public void VisibleDiagramCodeAndTexAreNotConvertedToSpeechOrTakenFromAnotherSource()
    {
        // :29: production text projection preserves visible code and TeX rather than speaking formulas.
        const string diagram = "Flow:\n\n```mermaid\ngraph TD\n  A-->B\n```\n\nDone.";
        Assert.Equal(["Flow:", "graph TD\n  A-->B", "Done."], ThreadFind.VisibleMarkdownBlocks(diagram));
        const string formula = "Area is $\\pi r^2$ here. Costs $5 or $10.";
        Assert.Equal("Area is \\pi r^2 here. Costs $5 or $10.", ThreadFind.VisibleMarkdown(formula));
    }

    [Fact]
    public void LinkedFileUsesAnExistingScopedLabelWhileBareWebAddressStaysLiteral()
    {
        // :46/:163: only an existing native visual file-reference label, not verbalization or spoken cues.
        InlineFileReference[] known = [new("app.ts", "src/app.ts", "L12", "", "")];
        const string input = "See [app.ts](src/app.ts#L12) and `lib/b.ts:10-20` to line 20 of app.ts";
        Assert.Equal("See app.ts:12 and lib/b.ts:10-20 to line 20 of app.ts", ThreadFind.VisibleMarkdown(input, known));
        Assert.Equal("See app.ts and lib/b.ts:10-20 to line 20 of app.ts", ThreadFind.VisibleMarkdown(input));
        const string bare = "https://github.com/pingdotgg/t3code/pull/35910";
        Assert.Equal(bare, ThreadFind.VisibleMarkdown(bare));
    }

    [Theory]
    [InlineData("Press ⌘K or `⌥⇧↓`, then ⎋. A → B.", "Press ⌘K or ⌥⇧↓, then ⎋. A → B.")]
    [InlineData("Done 🎉, all pass 👍.", "Done 🎉, all pass 👍.")]
    public void VisibleShortcutAndEmojiStaySymbols(string source, string visible)
    {
        // :73/:79/:207: display-only behavior. No key-name or emoji-name speech substitution.
        Assert.Equal(visible, ThreadFind.VisibleMarkdown(source));
    }

    [Fact]
    public void HeadingListAndTableKeepTheirSeparateSearchableBlocksWithoutAddedSpeechPunctuation()
    {
        // :88 and related renderer-only subset of :100/:238.
        const string input = "## Next steps\n\n1. Run the tests\n2. Push the branch:\n   - check CI\n\n| File | Change |\n| --- | --- |\n| a.ts | Adds `x` |\n\nSee (the docs)";
        Assert.Equal(["Next steps", "Run the tests", "Push the branch:", "check CI",
            "File", "Change", "a.ts", "Adds x", "See (the docs)"], ThreadFind.VisibleMarkdownBlocks(input));
        Assert.Single(Find(input, "Adds x"));
        Assert.Empty(Find(input, "Adds x."));
    }

    [Fact]
    public void NativeFindDistinguishesVisibleRepeatedWordsAndBlocksWithoutSpeechSourceMaps()
    {
        // :133/:238/:347: native hits locate separate visible occurrences in the same turn, not a playhead.
        const string input = "Intro.\n\nThe cat saw the **cat**.\n\nYes.\n\nYes.";
        var cats = Find(input, "cat").ToArray();
        Assert.Equal([0, 1], cats.Select(hit => hit.Occurrence));
        Assert.Equal([11, 23], cats.Select(hit => hit.Offset));
        Assert.Equal([0, 1], Find(input, "Yes.").Select(hit => hit.Occurrence));
        Assert.Equal(["Intro.", "The cat saw the cat.", "Yes.", "Yes."], ThreadFind.VisibleMarkdownBlocks(input));
    }

    [Fact]
    public void LongVisibleUnicodeRemainsCompleteWithoutInvokingSpeechChunking()
    {
        // :379: only preservation of the original visible text. This is not speech chunking.
        var input = "First sentence. " + string.Concat(Enumerable.Repeat("🙂", 15)) + " tail";
        Assert.Equal(input, ThreadFind.VisibleMarkdown(input));
    }

    private static IEnumerable<ThreadFindHit> Find(string source, string query) =>
        ThreadFind.TranscriptHits("fixture", "", source, [], [], [], [], [], static text => text, query, CancellationToken.None);
}
