using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class EditorFileCitationTests
{
    // T3 apps/web/src/markdown-links.test.ts:15, including its Windows spelling.
    [Fact]
    public void AcceptsAbsoluteFileDeepLinksOfKnownEditors()
    {
        const string file = "/Users/me/repo/file.md";
        Assert.Equal(new MarkdownFilePosition(file, 186),
            TranscriptMarkdown.ParseEditorFileLink("cursor://file/Users/me/repo/file.md:186"));
        Assert.Equal(new MarkdownFilePosition(file, 3, 7),
            TranscriptMarkdown.ParseEditorFileLink("vscode://file/Users/me/repo/file.md:3:7"));
        Assert.Equal(new MarkdownFilePosition(file),
            TranscriptMarkdown.ParseEditorFileLink("vscode-insiders://file/Users/me/repo/file.md"));
        Assert.Equal(new MarkdownFilePosition("C:/Users/me/repo/file.md", 3),
            TranscriptMarkdown.ParseEditorFileLink("VSCODE://file/C:/Users/me/repo/file.md:3"));
        Assert.Equal(new MarkdownFilePosition(file),
            TranscriptMarkdown.ParseEditorFileLink("vscodium://file/Users/me/repo/file.md"));
    }

    // :26, all original negative cases.
    [Fact]
    public void RejectsOtherHostsUserinfoRelativePathsAndUnknownSchemes()
    {
        string[] rejected =
        [
            "cursor://anysphere.cursor-deeplink/prompt?text=hi",
            "vscode://user@file/Users/me/repo/file.md",
            "vscode://file:8080/Users/me/repo/file.md",
            "vscode://vscode-remote/ssh-remote+example.com/home/user/project",
            "cursor://file",
            "cursor:file/Users/me/repo/file.md",
            "foo://file/Users/me/repo/file.md",
            "zed://file/Users/me/repo/file.md",
            "javascript:alert(1)",
            "./file.md",
            ""
        ];
        foreach (var value in rejected) Assert.Null(TranscriptMarkdown.ParseEditorFileLink(value));
    }

    [Fact]
    public void NoPathNormalizationTraversalAuthorityOrUntrustedArguments()
    {
        string[] rejected =
        [
            "/", "//host/file.cs", "/%2fhost/file.cs", "/%5c%5chost/file.cs", "/C:/../other.cs",
            "/dir/../file", "/dir/%2e%2E/file", "/%252e%252e/file", "/dir/./file", "/dir%2Fname/file",
            "/file.cs?mode=write", "/file.cs#section", "/file.cs:0", "/file.cs:2:0", "/file.cs:3:1:5",
            "/file.cs:2147483648", "/file.cs%00", "/file.cs%0D", "/file.cs:alternate", "/file.cs%3A1",
            "/C:/repo/file.cs:ADS", "/C:/repo./file.cs", "/file.cs%5C", "/file.cs%20", "/" + new string('x', 4096)
        ];
        foreach (var suffix in rejected) Assert.Null(TranscriptMarkdown.ParseEditorFileLink("vscode://file" + suffix));
    }

    [Fact]
    public void RequiresTheExactRecordedAbsoluteTargetAndKeepsGenericProtocolHandlersClosed()
    {
        const string href = "cursor://file/repo/src/a%20b.cs:20:5";
        var known = new InlineFileReference("authored alias", "/repo/src/a b.cs", "L7", "", "CS", 1);
        Assert.Null(TranscriptMarkdown.ResolveEditorCitation(href, []));
        Assert.Null(TranscriptMarkdown.ResolveEditorCitation("cursor://file/src/a%20b.cs:20:5", [known]));
        Assert.Null(TranscriptMarkdown.ResolveEditorCitation("cursor://file/REPO/src/a%20b.cs", [known]));
        Assert.Equal(known with { FileName = "a b.cs", LineRange = "L20", Column = 5 },
            TranscriptMarkdown.ResolveEditorCitation(href, [known]));
        Assert.Equal(known with { FileName = "a b.cs", LineRange = null, Column = null },
            TranscriptMarkdown.ResolveEditorCitation("cursor://file/repo/src/a%20b.cs", [known]));
        Assert.Null(TranscriptMarkdown.ResolveChatFileReference(href, [known], out _));
        Assert.False(ChatWebUrls.TryCreate(href, out _));
        Assert.Equal("a b.cs:20", ThreadFind.VisibleMarkdown($"[code]({href})", [known]));
        Assert.Equal("code", ThreadFind.VisibleMarkdown($"[code]({href})", []));
        var drive = known with { FullPath = @"C:\repo\src\a b.cs" };
        Assert.Equal(drive with { FileName = "a b.cs", LineRange = "L3", Column = null },
            TranscriptMarkdown.ResolveEditorCitation("VSCODE://file/C:/repo/src/a%20b.cs:3", [drive]));
    }
}
