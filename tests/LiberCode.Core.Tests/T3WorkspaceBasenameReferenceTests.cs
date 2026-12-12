using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspaceBasenameReferenceTests
{
    [Fact]
    public void SelectsExactFilenameFromRecordedReferencesBeforeSimilarName()
    {
        InlineFileReference similar = new("ChatView.test.tsx", "/fixture/apps/web/src/components/ChatView.test.tsx", null, "", "");
        InlineFileReference exact = new("ChatView.tsx", "/fixture/apps/web/src/components/ChatView.tsx", null, "", "");
        var item = new TurnActivityItem("activity", ActivityKind.FileEdit, "ChatView.tsx", "", "");

        Assert.Same(exact, TimelineToolOutput.MatchReferencedFile(item, [similar, exact]));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(item, [similar]));
    }

    [Fact]
    public void PackageRelativeAndRepeatedCheckoutLinksKeepTheRecordedFileAndSourceAnchor()
    {
        InlineFileReference cloud = new("http.ts", "/home/user/acme/packages/server/src/cloud/http.ts", null, "", "");
        InlineFileReference api = new("http.ts", "/home/user/acme/packages/web/src/api/http.ts", null, "", "");
        InlineFileReference server = new("index.ts", "/home/user/acme/packages/server/src/index.ts", null, "", "");
        InlineFileReference web = new("index.ts", "/home/user/acme/packages/web/src/index.ts", null, "", "");
        InlineFileReference[] files = [api, cloud, server, web];
        Assert.Equal(cloud with { LineRange = "L2", Column = 3 },
            TranscriptMarkdown.ResolveChatFileReference("cloud/http.ts#L2C3", files, out var shortened));
        Assert.True(shortened);
        Assert.Same(web, TranscriptMarkdown.ResolveChatFileReference("acme/packages/web/src/index.ts", files, out _));
        Assert.Null(TranscriptMarkdown.ResolveChatFileReference("src/index.ts", files, out _));
        Assert.Null(TranscriptMarkdown.ResolveChatFileReference("ud/http.ts", files, out _));
        Assert.Null(TranscriptMarkdown.ResolveFileReference("cloud/http.ts", files));
        Assert.Equal("http.ts:2", ThreadFind.VisibleMarkdown("[source](cloud/http.ts#L2C3)", files));
        Assert.Equal("ambiguous", ThreadFind.VisibleMarkdown("[ambiguous](src/index.ts)", files));
    }

    [Fact]
    public void ExactSpellingWinsAndOnlyAbsoluteLocalRecordsCanSupportAShortcut()
    {
        InlineFileReference windows = new("link.ts", @"C:\repo\foo\lib\link.ts", null, "", "");
        var other = windows with { FullPath = "/repo/bar/lib/link.ts" };
        Assert.Same(windows, TranscriptMarkdown.ResolveChatFileReference("lib/link.ts", [windows, windows], out _));
        Assert.Null(TranscriptMarkdown.ResolveChatFileReference("lib/link.ts", [windows, other], out _));
        Assert.Same(other, TranscriptMarkdown.ResolveChatFileReference(other.FullPath, [windows, other], out var shortened));
        Assert.False(shortened);
        foreach (var path in new[] { "../lib/link.ts", "./lib/link.ts", "lib/../lib/link.ts", "~/lib/link.ts",
                     "/lib/link.ts", "file:///lib/link.ts", "//server/lib/link.ts", "https://site/lib/link.ts" })
            Assert.Null(TranscriptMarkdown.ResolveChatFileReference(path, [other], out _));
        foreach (var path in new[] { "repo/lib/link.ts", "//share/repo/lib/link.ts", @"\\host\repo\lib\link.ts",
                     "/repo/../lib/link.ts", @"/repo/name\lib/link.ts", "https://host/lib/link.ts" })
            Assert.Null(TranscriptMarkdown.ResolveChatFileReference("lib/link.ts", [other with { FullPath = path }], out _));
    }
}
