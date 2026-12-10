using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3FileLinksTests
{
    // Frozen T3 packages/shared/src/fileLinks.test.ts:13.
    [Theory]
    [InlineData("/repo/src/index.ts", "/repo/test/index.ts", "repo/src", "repo/test")]
    [InlineData("/repo/a/src/index.ts", "/repo/b/src/index.ts", "a/src", "b/src")]
    public void DuplicateBasenamesUseShortestDistinguishingFolderWithTwoSegmentMinimum(
        string first, string second, string firstSuffix, string secondSuffix)
    {
        var folders = MarkdownFileLinks.BuildFileLinkParentSuffixByPath([first, second]);
        Assert.Equal(new[] { new KeyValuePair<string, string>(first, firstSuffix), new(second, secondSuffix) }, folders.ToArray());
    }

    // Frozen T3 :34.
    [Theory]
    [InlineData("/repo/src/app.ts", null, null, null, null, "app.ts", new string[] { "app.ts" })]
    [InlineData("/repo/src/app.ts", 12, null, null, "repo/src", "app.ts · repo/src · L12", new string[] { "app.ts", "12" })]
    [InlineData("/repo/L1.ts", 3, null, 40, null, "L1.ts · L3–40", new string[] { "L1.ts", "3", "40" })]
    [InlineData("/repo/a b.ts", 7, 9, null, null, "a b.ts · L7:C9", new string[] { "a b.ts", "7" })]
    public void LabelPartsFindOnlyNameAndLines(string path, int? line, int? column, int? end, string? folder,
        string expected, string[] parts)
    {
        var folders = new Dictionary<string, string>();
        if (folder is not null) folders[path] = folder;
        var label = MarkdownFileLinks.FileLinkLabel(new(path, line, column, end), folders);
        Assert.Equal(expected, label);
        Assert.Equal(parts, MarkdownFileLinks.FileLinkLabelParts(label).Select(part => label[part.Start..part.End]));
    }

    // Frozen T3 :56.
    [Theory]
    [InlineData("file:///D:/Programme/t3code/OpenInPicker.tsx#L69", "D:/Programme/t3code/OpenInPicker.tsx", "#L69")]
    [InlineData("file://localhost/home/me/notes.md", "/home/me/notes.md", "")]
    public void FileUrlsPreservePathAndSeparateTheFragment(string href, string path, string hash)
    {
        Assert.Equal(new MarkdownFileLinks.FileUrlDestination(path, hash), MarkdownFileLinks.ParseFileUrlHref(href));
        Assert.Equal(path, MarkdownFileLinks.Parse(href)?.Path);
    }

    // Frozen T3 :69.
    [Theory]
    [InlineData("src/main.ts:12:5", "", "src/main.ts", 12, 5, null)]
    [InlineData("src/main.ts", "#L18C2", "src/main.ts", 18, 2, null)]
    [InlineData("src/main.ts:42-64", "", "src/main.ts", 42, null, 64)]
    public void SplitsColonAndHashPositionWithoutLosingColumnOrEndLine(
        string input, string hash, string path, int line, int? column, int? end) =>
        Assert.Equal(new MarkdownFilePosition(path, line, column, end), MarkdownFileLinks.SplitFilePathPosition(input, hash));

    // Frozen T3 :79.
    [Theory]
    [InlineData("../operations/a.md", "/repo/docs/internals", "/repo/docs/operations/a.md")]
    [InlineData("./a/./b/../c/", "/repo/docs/", "/repo/docs/a/c/")]
    [InlineData(@"..\..\b.ts", @"C:\repo\a", @"C:\b.ts")]
    [InlineData("../x.ts", @"\\server\share\a", @"\\server\share\x.ts")]
    public void MarkdownRelativeTargetsCollapseWithoutChangingRoot(string path, string baseDirectory, string expected) =>
        Assert.Equal(expected, MarkdownFileLinks.ResolveMarkdownLinkPath(path, baseDirectory));

    // Frozen T3 :88.
    [Theory]
    [InlineData("../../../b.ts", "/repo/a", "/repo/a/../../../b.ts")]
    [InlineData("../../x.ts", @"\\server\share\a", @"\\server\share\a\..\..\x.ts")]
    [InlineData(@"../\evil\share\x.txt", "/repo", @"/repo/../\evil\share\x.txt")]
    public void MarkdownDestinationsThatWouldEscapeOrBecomeNetworkStayUncollapsed(
        string path, string baseDirectory, string expected) =>
        Assert.Equal(expected, MarkdownFileLinks.ResolveMarkdownLinkPath(path, baseDirectory));

    // Frozen T3 :100.
    [Theory]
    [InlineData("/tmp/artifacts/link/../only.txt")]
    [InlineData(@"C:\artifacts\link\..\only.txt")]
    [InlineData("~/link/../only.txt")]
    public void AbsoluteAndHomeMarkdownPathsRemainAuthored(string path) =>
        Assert.Equal(path, MarkdownFileLinks.ResolveMarkdownLinkPath(path, "/repo/docs"));

    // Frozen T3 :111.
    [Theory]
    [InlineData(@"src\index.ts:12:7", @"C:\Users\Jane Doe\project", @"C:\Users\Jane Doe\project\src\index.ts:12:7")]
    [InlineData("src/index.ts:12", "/home/jane/project", "/home/jane/project/src/index.ts:12")]
    [InlineData("./reports/draft.md:2", "/home/jane/project", "/home/jane/project/reports/draft.md:2")]
    [InlineData("~/notes.md:3", "/root/project", "/root/notes.md:3")]
    [InlineData("~/notes.md:3", "/rootfs/project", "~/notes.md:3")]
    [InlineData("link/../only.txt", "/workspace", "/workspace/link/../only.txt")]
    public void TerminalCwdJoinIsLexicalAndPreservesPotentialSymlinkTraversal(string path, string cwd, string result) =>
        Assert.Equal(result, MarkdownFileLinks.ResolvePathLinkTarget(path, cwd));

    // Frozen T3 :127.
    [Fact]
    public void WindowsTerminalAbsoluteSpellingIsNotRewritten() =>
        Assert.Equal("C:/Users/julius/project/src/main.ts:12",
            MarkdownFileLinks.ResolvePathLinkTarget("C:/Users/julius/project/src/main.ts:12", @"C:\Users\julius\project"));

    // Frozen T3 :134; the loop contains one parameter.
    [Theory]
    [InlineData(@"C:\users\alice\project", @"C:\users\alice\notes.md:3")]
    public void WindowsHomeSpellingIsCaseInsensitive(string cwd, string target) =>
        Assert.Equal(target, MarkdownFileLinks.ResolvePathLinkTarget("~/notes.md:3", cwd));

    [Theory]
    [InlineData("file:///work/read%20me.md", "/work/read me.md", null, null)]
    [InlineData("file:///work/report.txt:12#L5C3", "/work/report.txt:12", 5, 3)]
    [InlineData("file:///work/report.txt%3A12#L5C3", "/work/report.txt:12", 5, 3)]
    public void FileUriWithAnExplicitAnchorKeepsTheLiteralFilePath(string href, string expectedPath, int? line, int? column)
    {
        var parsed = MarkdownFileLinks.Parse(href);
        Assert.True(parsed == new MarkdownFilePosition(expectedPath, line, column),
            "A file URI keeps its literal pathname separately from the explicit anchor.");
        var intended = new InlineFileReference(expectedPath.Split('/')[^1], expectedPath, null, "", "");
        var other = new InlineFileReference("report.txt", "/work/report.txt", null, "", "");
        var range = line.HasValue ? FormattableString.Invariant($"L{line}") : null;
        Assert.Equal(intended with { LineRange = range, Column = column },
            TranscriptMarkdown.ResolveFileReference(href, [other, intended]));
        if (line.HasValue)
            Assert.Null(TranscriptMarkdown.ResolveFileReference(href, [other]));
    }

    [Fact]
    public void RealReferencedFileConsumerUsesOnlyOneDecodeAndRejectsSharesAndUnknownReferences()
    {
        var known = new InlineFileReference("note %23.md", "/tmp/repo/note %23.md", null, "", "");
        Assert.Equal(known with { LineRange = "L18", Column = 2 },
            TranscriptMarkdown.ResolveFileReference("file://localhost/tmp/repo/note%20%2523.md#L18C2", [known]));
        Assert.Null(TranscriptMarkdown.ResolveFileReference("file://localhost/tmp/unknown.md", [known]));
        var share = new InlineFileReference("fixture.txt", @"\\server\share\fixture.txt", null, "", "");
        Assert.Null(TranscriptMarkdown.ResolveFileReference("file://server/share/fixture.txt#L8", [share]));
        Assert.Null(MarkdownFileLinks.ResolveTarget(@"../\server\share\fixture.txt", "/repo"));
        Assert.Equal(new MarkdownFilePosition("src/main.ts", 21), MarkdownFileLinks.SplitFilePathPosition("src/main.ts:21-12"));
    }
}
