using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownImageSourceTextTests
{
    // Frozen T3 apps/mobile-nitro/src/features/thread/messageImageSource.test.ts:28,49.
    // Lexical strings only; the production file/raster loader is not called.
    [Fact]
    public void FileUriSeparatesItsFragmentFromAnEncodedHashInTheFilename()
    {
        const string source = "file:///fixture/My%20Shots/frame%231%2520.png#dark";
        var raw = Assert.IsType<MarkdownFileLinks.FileUrlDestination>(MarkdownFileLinks.ParseFileUrlHref(source));
        Assert.Equal("/fixture/My%20Shots/frame%231%2520.png", raw.Path);
        Assert.Equal("#dark", raw.Hash);
        Assert.Equal(new MarkdownFilePosition("/fixture/My Shots/frame#1%20.png"), MarkdownFileLinks.Parse(source));
    }

    [Fact]
    public void WorkspaceAndMarkdownDirectoryAreDifferentLexicalBases()
    {
        const string workspace = "/fixture/work";
        Assert.Equal("/fixture/work/screenshots/after.png",
            MarkdownFileLinks.ResolveTarget("./screenshots/after.png", workspace));
        Assert.Equal("/fixture/work/docs/diagram.svg",
            MarkdownFileLinks.ResolveTarget("diagram.svg", workspace, "/fixture/work/docs"));
    }
}
