using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Parity probes for T3 15a3ce8 packages/shared/src/markdownLinks.test.ts. All paths are inert strings.</summary>
public sealed class T3MarkdownLinksTests
{
    [Theory] // L18–23
    [InlineData("validates the input", false)]
    [InlineData("example.ts:12", true)]
    public void FileLabelsOnlyReplaceTheFilenameWhenTheyNameTheFile(string label, bool expected)
        => Assert.Equal(expected, MarkdownFileLinks.HasFileLabel(label, "/repo/src/example.ts:12"));

    [Theory] // L28–42
    [InlineData(@"src\main.ts", "src/main.ts")]
    [InlineData("allocator.cc:217", "allocator.cc:217")]
    [InlineData("src/http.ts:42-64", "src/http.ts:42-64")]
    [InlineData("origin/main", null)]
    [InlineData("z-ai/glm-5.3", null)]
    [InlineData("docker/Dockerfile", "docker/Dockerfile")]
    [InlineData("/tmp/claude-1000/...", null)]
    [InlineData("/Users/me/Path Test/notes with spaces.md", "/Users/me/Path Test/notes with spaces.md")]
    [InlineData("cd /tmp && ls", null)]
    public void InlineCodeDistinguishesFilesFromCommandsVersionsAndBranchNames(string code, string? expected)
        => Assert.Equal(expected, MarkdownFileLinks.ClassifyInlineCode(code));

    [Theory] // L46–53; also the consumer half of L55–69 (not T3's producer serialization)
    [InlineData("C:%5Crepo%5Cimage.png", @"C:\repo\image.png")]
    [InlineData("app/routes/posts.$postId.tsx", "app/routes/posts.$postId.tsx")]
    [InlineData("app/(marketing)/page.tsx:12", "app/(marketing)/page.tsx")]
    [InlineData("pages/posts/%5Bid%5D.tsx", "pages/posts/[id].tsx")]
    [InlineData("docs/My%20File%20%28draft%29.md", "docs/My File (draft).md")]
    public void MarkdownDestinationsDecodePathsWithoutErasingRoutingPunctuation(string href, string expected)
        => Assert.Equal(expected, MarkdownFileLinks.Parse(href)?.Path);

    [Fact]
    public void EscapedHashInExplicitRelativeTargetIsPartOfThePath()
        => Assert.Equal("/workspace/project/C#/Program.cs", MarkdownFileLinks.ResolveTarget("./C%23/Program.cs", "/workspace/project"));

    [Theory] // L71–80
    [InlineData("https://example.com/docs")]
    [InlineData("TODO:12")]
    [InlineData("me@example.com")]
    [InlineData("sandbox://server/share/notes.txt")]
    [InlineData("sandbox:/%2Fserver/share/notes.txt")]
    [InlineData("sandbox:/%5Cserver/share/notes.txt")]
    public void WebEmailsUnqualifiedAnnotationsAndSandboxNetworkPathsAreNotFiles(string href)
        => Assert.Null(MarkdownFileLinks.Parse(href));

    [Fact] // L82–92
    public void SandboxAbsolutePathRetainsLineColumnAndEscapedHash()
    {
        const string href = "Sandbox:/Users/me/agent-output/example/brief%20%23final.txt#L3C2";
        Assert.Equal(new("/Users/me/agent-output/example/brief #final.txt", 3, 2), MarkdownFileLinks.Parse(href));
        Assert.Equal("/Users/me/agent-output/example/brief #final.txt:3:2", MarkdownFileLinks.ResolveTarget(href, "/Users/me/repo"));
    }

    [Theory] // L95–101
    [InlineData("pastexam/線性代數/exam_易志偉.pdf", "pastexam/線性代數/exam_易志偉.pdf")]
    [InlineData("Résumé%20final.pdf", "Résumé final.pdf")]
    [InlineData("資料.備份", "資料.備份")]
    public void RecognizesUnicodeRelativePaths(string href, string path)
        => Assert.Equal(path, MarkdownFileLinks.Parse(href)?.Path);

    [Theory] // L103–114
    [InlineData("/repo/src/http.ts:42-64")]
    [InlineData("/repo/src/http.ts#L42-L64")]
    public void ReadsLineRangesButResolvesToTheFirstLine(string href)
    {
        Assert.Equal(new("/repo/src/http.ts", 42, null, 64), MarkdownFileLinks.Parse(href));
        Assert.Equal("/repo/src/http.ts:42", MarkdownFileLinks.ResolveTarget(href));
    }

    [Theory] // L118–130
    [InlineData("``./a/shared.ts`` and `./b/shared.ts`", new string[] { "./a/shared.ts", "./b/shared.ts" })]
    [InlineData("~~~\n`./a/shared.ts`\n~~~\n`./b/shared.ts`", new string[] { "./b/shared.ts" })]
    [InlineData("[^`src/a/index.ts`]: ***\n`src/b/index.ts`", new string[] { "src/b/index.ts" })]
    public void InlineCodeHonorsWholeDelimitersAndSkipsCodeAndDefinitionBlocks(string source, string[] expected)
        => Assert.Equal(expected, TranscriptMarkdown.InlineCodeSpans(source));

    [Theory] // L134–160, encoded producer output fixture at L140 is composition-consumer only.
    [InlineData("[a\n***\nb](src/a.ts) [a.ts](lib/a.ts)", new string[] { "lib/a.ts" })]
    [InlineData("[a [b](x) [c \\[d](y) [e\\]](z)", new string[] { "x", "y", "z" })]
    [InlineData("[literal](\n\n./old/a.ts)\n\n[actual](./new/a.ts)", new string[] { "./new/a.ts" })]
    [InlineData("[a]( \n \n<./old/a.ts>) [b](\n./new/a.ts)", new string[] { "./new/a.ts" })]
    [InlineData("- run `vp\n- [shared.ts](./a/shared.ts) or `b`", new string[] { "./a/shared.ts" })]
    [InlineData("See [pages/posts/[id].tsx](pages/posts/%5Bid%5D.tsx) now", new string[] { "pages/posts/%5Bid%5D.tsx" })]
    [InlineData("[a](</tmp/one/a.ts >) [b]( /tmp/two/b.ts )", new string[] { "/tmp/one/a.ts ", "/tmp/two/b.ts" })]
    [InlineData("```md\n- [Setup](./a/README.md)\n```\n\nSee [README.md](./b/README.md)", new string[] { "./b/README.md" })]
    [InlineData("Write `[Setup](./a/README.md)` as [README.md](./b/README.md)", new string[] { "./b/README.md" })]
    [InlineData("[a](/x/app/(a)/page.tsx) [b](/x/app/(b)/page.tsx)", new string[] { "/x/app/(a)/page.tsx", "/x/app/(b)/page.tsx" })]
    public void MarkdownTokensRespectParagraphsCodeAndBalancedDestinations(string source, string[] expected)
        => Assert.Equal(expected, TranscriptMarkdown.LinkDestinations(source));

    [Theory] // L165–194 and L207–213
    [InlineData("src/Example.cs", @"C:\repo", null, @"C:\repo\src\Example.cs")]
    [InlineData(@"src\Example.cs", @"C:\repo", null, @"C:\repo\src\Example.cs")]
    [InlineData("../operations/a.md:12", "/repo", "/repo/docs/internals", "/repo/docs/operations/a.md:12")]
    [InlineData("/tmp/artifacts/link/../only.txt", "/repo", "/repo/docs", "/tmp/artifacts/link/../only.txt")]
    [InlineData("script.ts:10", "/Users/julius/project", null, "/Users/julius/project/script.ts:10")]
    [InlineData("/Users/julius/project/src/main.ts#L42C7", null, null, "/Users/julius/project/src/main.ts:42:7")]
    [InlineData("/D:/Programme/t3code/apps/web/src/components/chat/OpenInPicker.tsx#L69", null, null, "D:/Programme/t3code/apps/web/src/components/chat/OpenInPicker.tsx:69")]
    public void ResolutionIsLexicalAcrossPlatformsAndPreservesAbsoluteSymlinkSegments(string href, string? root,
        string? markdownFolder, string expected) => Assert.Equal(expected, MarkdownFileLinks.ResolveTarget(href, root, markdownFolder));

    [Fact] // L196–205: lexical string classification only; no opened path.
    public void NetworkPathRequiresTheExplicitWorkspaceShareAndStillDoesNotGrantAnOpen()
    {
        const string share = @"\\server\share";
        Assert.Equal(@"\\server\share\workspace-image.svg", MarkdownFileLinks.ResolveTarget("file://server/share/workspace-image.svg", share));
        Assert.Null(MarkdownFileLinks.ResolveTarget("file://other.invalid/s/x.ts", share));
        Assert.Null(MarkdownFileLinks.ResolveTarget(@"\\other.invalid\s\x.ts", share));
        Assert.Null(MarkdownFileLinks.ResolveTarget(@"\\server\share\..\private\x.ts", share));
        Assert.Null(TranscriptMarkdown.ResolveFileReference("file://server/share/workspace-image.svg",
            [new("workspace-image.svg", @"\\server\share\workspace-image.svg", null, "", "")]));
    }

    [Fact] // portable matcher counterpart to L231, not ICU-source certification.
    public void PortableInlineMatcherAcceptsBracketedRouteNaming()
        => Assert.Equal("routes/[id]/+page.svelte", MarkdownFileLinks.ClassifyInlineCode("routes/[id]/+page.svelte"));

    [Fact]
    public void SharedTranscriptIndexAndReferenceLookupUseBalancedTargetsButNeverInventAuthority()
    {
        const string href = "app/(marketing)/page.tsx#L42-L64";
        var known = new InlineFileReference("page.tsx", "app/(marketing)/page.tsx", null, "", "");
        Assert.Equal("L42-L64", TranscriptMarkdown.ResolveFileReference(href, [known])?.LineRange);
        Assert.Null(TranscriptMarkdown.ResolveFileReference(href, []));
        Assert.Null(TranscriptMarkdown.ResolveFileReference("/private/hidden.txt", [known]));
        Assert.Equal("See preview, then continue", ThreadFind.VisibleMarkdown($"See [preview]({href}), then continue"));
    }
}
