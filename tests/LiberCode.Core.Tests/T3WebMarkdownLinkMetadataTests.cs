using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WebMarkdownLinkMetadataTests
{
    // apps/web/src/markdown-links.test.ts:46; these strings are never opened.
    [Fact]
    public void RelativeTargetsUseTheAuthoredFileDirectoryNotTheWorkspaceRoot()
    {
        Assert.Equal("/tmp/report/appendix.md", MarkdownFileLinks.ResolveTarget("appendix.md", "/repo", "/tmp/report"));
        var makefile = Assert.IsType<string>(MarkdownFileLinks.ClassifyInlineCode("Makefile:12"));
        Assert.Equal("/tmp/report/Makefile:12", MarkdownFileLinks.ResolveTarget(makefile, "/repo", "/tmp/report"));
        Assert.Equal("/repo/docs/src/main.ts", MarkdownFileLinks.ResolveTarget("src/main.ts", "/repo", "/repo/docs"));
    }

    // :62: code-span classification (not an explicit Markdown link).
    [Fact]
    public void ALineSuffixDistinguishesAnInlineReferenceFromABareFilename()
    {
        Assert.Equal("script.ts:10", MarkdownFileLinks.ClassifyInlineCode("script.ts:10"));
        Assert.Equal(new MarkdownFilePosition("script.ts", 10), MarkdownFileLinks.Parse("script.ts:10"));
        Assert.Null(MarkdownFileLinks.ClassifyInlineCode("AGENTS.md"));
    }

    // :70: opaque literal code; no addressing, requests or an IO call.
    [Theory]
    [InlineData("127.0.0.1:3000")]
    [InlineData("localhost:3000")]
    [InlineData("example.com/index.html")]
    [InlineData("example.com:8080")]
    [InlineData("10.0.0.1:80:1")]
    [InlineData("localhost/index.html")]
    [InlineData("example.uk/index.html")]
    [InlineData("example.JP/index.html")]
    [InlineData("example.cc/index.html")]
    public void VerifiedHostAndPortSpellingsStayLiteral(string source) =>
        Assert.Null(MarkdownFileLinks.ClassifyInlineCode(source));

    [Theory]
    [InlineData("allocator.cc:217")]
    [InlineData("./example.uk/index.html")]
    [InlineData("assets.localized/index.html")]
    public void CountrySuffixGuardDoesNotConsumeExplicitOrUnambiguousFileSpellings(string source) =>
        Assert.Equal(source, MarkdownFileLinks.ClassifyInlineCode(source));

    // :90: the native consumer only accepts an existing reference, not a fresh index lookup.
    [Fact]
    public void KnownBareReferenceRetainsIndexedSpellingLineAndColumn()
    {
        const string input = "user.ts:261:7";
        var known = new InlineFileReference("user.ts", @"C:\Users\alice\project\src\discord\events\user.ts", null, "", "");
        Assert.Null(TranscriptMarkdown.ResolveFileReference(input, []));
        Assert.Equal(known with { LineRange = "L261", Column = 7 }, TranscriptMarkdown.ResolveFileReference(input, [known]));
    }
}
