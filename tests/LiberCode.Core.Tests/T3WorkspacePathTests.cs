using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspacePathTests
{
    [Theory]
    [InlineData("'/Users/me/Monarch Money'", "/Users/me/Monarch Money")]
    [InlineData(@"/Users/me/Bob\'s\ Stuff", "/Users/me/Bob's Stuff")]
    [InlineData("\"C:\\Users\\me\\My Code\"", @"C:\Users\me\My Code")]
    [InlineData("'/Users/me/My Code'", "/Users/me/My Code")]
    [InlineData(@"C:\Users\me\code", @"C:\Users\me\code")]
    [InlineData(@"//server/share", null)]
    [InlineData(@"\/server/share", null)]
    [InlineData("\"\\\\server\\share\"", null)]
    [InlineData("https://fixture.invalid/folder", null)]
    [InlineData("line\nbreak", null)]
    public void ExplicitFolderClipboardTextDoesNotProvidePathAuthority(string value, string? expected)
        => Assert.Equal(expected, WorkspaceFolderPaste.FullPath(value));

    [Fact]
    public async Task ExistingScopedPreviewReadsLiteralLocalNamesAndRejectsEscapeOrAlias()
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("t3-path-proof-");
        try
        {
            var root = temp.CreateSubdirectory("project");
            var sibling = temp.CreateSubdirectory("project-two");
            var other = temp.CreateSubdirectory("other");
            const string content = "isolated fixture";
            var report = Path.Combine(root.FullName, "report:123");
            var otherFile = Path.Combine(other.FullName, "notes.md");
            File.WriteAllText(report, content);
            File.WriteAllText(otherFile, content);
            root.CreateSubdirectory("docs/a");
            var inside = Path.Combine(root.FullName, "docs/b.md");
            File.WriteAllText(inside, content);
            File.WriteAllText(Path.Combine(sibling.FullName, "a.ts"), content);

            string? Route(string value) => WorkspaceFilePreviewRoute.Resolve(value, root.FullName, [root.FullName]).Path;
            Assert.Equal(report, Route("report:123"));
            Assert.Equal(inside, Route("docs/a/../b.md"));
            Assert.Equal(inside, Route("docs/b.md"));
            Assert.Null(Route("../other/notes.md"));
            Assert.Null(Route(Path.Combine(root.FullName, "../other/notes.md")));
            Assert.Null(Route(Path.Combine(sibling.FullName, "a.ts")));
            Assert.Null(Route(root.FullName.Replace("/project", "/Project", StringComparison.Ordinal) + "/docs/b.md"));
            Assert.Null(Route(@"\\SERVER\Share\Repo\src\main.ts"));
            Assert.NotNull(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(report, root.FullName, [root.FullName]));
            Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(otherFile, root.FullName, [root.FullName]));
            var alias = Path.Combine(root.FullName, "alias.md");
            File.CreateSymbolicLink(alias, otherFile);
            Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(alias, root.FullName, [root.FullName]));
        }
        finally { temp.Delete(recursive: true); }
    }
}
