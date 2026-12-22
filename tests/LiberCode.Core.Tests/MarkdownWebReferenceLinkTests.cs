using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownWebReferenceLinkTests
{
    [Fact]
    public void FindsTheFrozenDefinitionImmediatelyAfterAHeading()
    {
        const string source = "# Title\n[a]: https://x.dev";
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        var definition = Assert.Single(references.Definitions);
        Assert.Equal("[a]: <https://x.dev>", $"[{definition.Id}]: <{definition.Destination}>");
        Assert.Equal("[a]: https://x.dev", source[definition.Source]);
        Assert.False(references.IsDefinitionLine(0));
        Assert.Equal(1, definition.Line);
        Assert.True(references.IsDefinitionLine(1));
    }

    [Theory]
    [InlineData("[a]", "a")]
    [InlineData("[label 🚀][a]", "label 🚀")]
    [InlineData("[a][]", "a")]
    public void LinkAndDefinitionPreserveTheirOriginalUtf16SourceSpans(string token, string label)
    {
        const string prefix = "😀 Read ";
        const string definitionLine = "  [a]: <https://x.dev/doc?q=1>";
        var source = prefix + token + " then stop.\r\n\r\n" + definitionLine + "\r\n";
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        Assert.True(references.TryReadLink(source, prefix.Length, out var link));
        Assert.Equal(label, link.Label);
        Assert.Equal("https://x.dev/doc?q=1", link.Destination);
        Assert.Equal(prefix.Length + token.Length, link.End);
        Assert.Equal(token, source[prefix.Length..link.End]);

        var definition = Assert.Single(references.Definitions);
        Assert.Equal(definitionLine, source[definition.Source]);
        Assert.Equal("\r\n", source[definition.Source.End.Value..]);
        Assert.Equal(token + " then stop.\r\n\r\n" + definitionLine,
            source[prefix.Length..definition.Source.End.Value]);
    }

    [Fact]
    public void FirstValidDefinitionWinsAndInlineLinksKeepTheirExistingTarget()
    {
        const string source = "[go][MIX] [MIX](https://inline.dev/a) [unknown]\n\n" +
            "[mix]: javascript:ignored\n\n[mix]: https://first.dev/a\n[MIX]: https://second.dev/a\n";
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        Assert.True(references.TryReadLink(source, 0, out var reference));
        Assert.Equal("https://first.dev/a", reference.Destination);
        var inlineStart = source.IndexOf("[MIX](", StringComparison.Ordinal);
        Assert.False(references.TryReadLink(source, inlineStart, out _));
        Assert.True(TranscriptMarkdown.TryReadInlineLink(source, inlineStart, out var inline));
        Assert.Equal("https://inline.dev/a", inline.Destination);
        Assert.False(references.TryReadLink(source, source.IndexOf("[unknown]", StringComparison.Ordinal), out _));
    }

    [Theory]
    [InlineData("javascript:fixture")]
    [InlineData("file:///fixture/inert")]
    [InlineData("data:text/plain,fixture")]
    [InlineData("//x.dev/inert")]
    [InlineData("https://fixture:secret@x.dev/inert")]
    [InlineData("https://x.dev \"a title is not part of the narrow native grammar\"")]
    public void UnsupportedDestinationsRemainUnresolved(string destination)
    {
        var source = $"[x]\n\n[x]: {destination}";
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        Assert.Empty(references.Definitions);
        Assert.False(references.TryReadLink(source, 0, out _));
    }

    [Fact]
    public void NestedCodeAndParagraphContinuationDoNotDeclareReferenceDefinitions()
    {
        const string source = """
            [fenced] [indented] [quoted] [list] [continuation] [valid]

            ```text
            [fenced]: https://x.dev/fenced
            ```

                [indented]: https://x.dev/indented

            > [quoted]: https://x.dev/quoted

            - [list]: https://x.dev/list

            paragraph is still running
            [continuation]: https://x.dev/continuation

            [valid]: https://x.dev/valid
            """;
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        Assert.Equal("valid", Assert.Single(references.Definitions).Id);
        foreach (var name in new[] { "fenced", "indented", "quoted", "list", "continuation" })
            Assert.False(references.TryReadLink(source, source.IndexOf($"[{name}]", StringComparison.Ordinal), out _));
        Assert.True(references.TryReadLink(source, source.IndexOf("[valid]", StringComparison.Ordinal), out var link));
        Assert.Equal("https://x.dev/valid", link.Destination);
    }

    [Fact]
    public void DefinitionKeysAreBounded()
    {
        var source = string.Join('\n', Enumerable.Range(0, 129).Select(index => $"[key-{index}]: https://x.dev/{index}"));
        var references = TranscriptMarkdown.ReadWebReferenceLinks(source);
        Assert.Equal(128, references.Definitions.Count);
        Assert.True(references.TryReadLink("[key-0]", 0, out _));
        Assert.False(references.TryReadLink("[key-128]", 0, out _));
    }
}
