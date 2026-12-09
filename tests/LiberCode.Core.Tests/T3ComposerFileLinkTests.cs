using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerFileLinkTests
{
    // T3 15a3ce8 markdownLinks.test.ts:55–61, "reads back the composer's link to %s"
    // Exact two upstream parameters through the production producer and shared reader.
    [Theory]
    [InlineData("pages/posts/[id].tsx", "[&#91;id&#93;.tsx](pages/posts/%5Bid%5D.tsx)")]
    [InlineData("docs/My File (draft).md", "[My File (draft).md](docs/My%20File%20%28draft%29.md)")]
    public void ReadsBackTheComposersLink(string path, string serialized)
    {
        Assert.Equal(serialized, ComposerFileLink.Serialize(path));
        Assert.Equal(serialized, ComposerFileLink.SerializeReadableSelection(path));
        Assert.True(TranscriptMarkdown.TryReadInlineLink(serialized, 0, out var link));
        Assert.Equal(serialized.Length, link.End);
        Assert.Equal(path, MarkdownFileLinks.Parse(link.Destination)?.Path);
    }

    // T3 15a3ce8 markdownLinks.test.ts:64–69, "resolves the composer's link to %s"
    [Fact]
    public void ResolvesTheComposersCSharpDirectoryAgainstItsWorkspace()
    {
        var serialized = ComposerFileLink.SerializeReadableSelection("C#/Program.cs");
        Assert.Equal("[Program.cs](./C%23/Program.cs)", serialized);
        var href = Assert.Single(TranscriptMarkdown.LinkDestinations(serialized!));
        Assert.Equal("/workspace/project/C#/Program.cs", MarkdownFileLinks.ResolveTarget(href, "/workspace/project"));
    }

    // T3 15a3ce8 markdownLinks.test.ts:134, concrete parameter at :140.
    [Fact]
    public void ExtractsDestinationFromRealComposerTextWithoutEatingSurroundingProse()
    {
        var serialized = ComposerFileLink.Serialize("pages/posts/[id].tsx");
        Assert.Equal("pages/posts/%5Bid%5D.tsx", Assert.Single(TranscriptMarkdown.LinkDestinations($"See {serialized} now")));
    }

    // Producer packages/shared/src/composerTrigger.ts:14–53.
    [Theory]
    [InlineData("docs/[a]_b*.md", "[&#91;a&#93;\\_b\\*.md](./docs/%5Ba%5D_b*.md)")]
    [InlineData("C:\\Projects\\a b.md", "[a b.md](C:%5CProjects%5Ca%20b.md)")]
    [InlineData("docs/a&#?{}.md", "[a\\&#?{}.md](./docs/a%26%23%3F%7B%7D.md)")]
    [InlineData("example:notes.md", "[example:notes.md](./example:notes.md)")]
    public void EncodesTheExactProducerShapeWithoutTreatingFileNamesAsUris(string path, string expected) =>
        Assert.Equal(expected, ComposerFileLink.Serialize(path));

    [Theory]
    [InlineData("docs/not`link.md")]
    [InlineData("docs/notes<draft>.md")]
    [InlineData("docs/file:12")]
    [InlineData(@"\\server\share\private.md")]
    public void DoesNotPromoteAnUnroundtrippableSelectionToAFileLink(string path) =>
        Assert.Null(ComposerFileLink.SerializeReadableSelection(path));
}
