using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SettledChatFootnoteTests
{
    [Fact]
    public void OrdinaryStandaloneReferencesKeepRawFindAndCopyLabels()
    {
        const string source = "First[^note].\n\nSecond[^note].\n\nEscaped \\[^note] and code `[^note]`.\n\n```text\nliteral [^note]: code-only\n```\n\n[^note]: Definition.";
        var notes = TranscriptMarkdown.ReadStandaloneSettledFootnotes(source);
        Assert.Single(notes.Definitions);
        Assert.Equal(new[] { "note", "note" }, notes.References.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2 }, notes.References.Select(r => r.Occurrence));
        Assert.All(notes.References, reference => Assert.Equal("[^note]", source[reference.Source]));
        var blocks = ThreadFind.VisibleMarkdownBlocks(source).ToArray();
        Assert.Equal(6, blocks.Sum(block => ThreadFind.Occurrences(block, "[^note]").Count()));
        Assert.Equal(new[] { (5, 1) }, ThreadFind.LayoutOccurrences("First\uFFFC.", "[^note]", [(5, "[^note]")]));
    }

    [Theory]
    [InlineData("First[^note].\n\n[^note]: Definition.\n    continuation")]
    [InlineData("First[^note].\n\n[^note]: Definition.\nAdjacent")]
    [InlineData("First[^note].\n\n[^note]: Definition.\n\n[^NOTE]: Another.")]
    [InlineData("**First[^note].**\n\n[^note]: Definition.")]
    [InlineData("First[^note].\nsecond paragraph line\n\n[^note]: Definition.")]
    [InlineData("First[^note].\n\n<details>\n\n[^note]: Definition.\n\n</details>")]
    [InlineData("First[^note].")]
    [InlineData("Visit https://example.com/path[^note].\n\n[^note]: Definition.")]
    [InlineData("# Heading [^note].\n\n[^note]: Definition.")]
    [InlineData("First[^note].\n\n[^note]: https://example.com")]
    [InlineData("First[^note].\n\n[^note]: [link](https://example.com)")]
    [InlineData("First[^note].\n\n[^note]: `code`")]
    public void UnsupportedOrAmbiguousBodyRemainsOrdinaryMarkdown(string source)
    {
        var notes = TranscriptMarkdown.ReadStandaloneSettledFootnotes(source);
        Assert.Empty(notes.References);
        Assert.Empty(notes.Definitions);
    }
}
