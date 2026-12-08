using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspaceFilePreviewTests
{
    // T3 15a3ce8 apps/web/src/components/files/FilePreviewPanel.test.ts:55
    // opens %s in the appropriate workspace surface (2 input rows).
    [Theory]
    [InlineData(false, WorkspaceFilePreviewKind.Explorer)]
    [InlineData(true, WorkspaceFilePreviewKind.File)]
    public void WorkspaceRootOpensExplorerAndNestedAbsoluteFileKeepsItsPath(bool nested, WorkspaceFilePreviewKind expected)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "repo", "project"));
        var target = nested ? Path.Combine(root, "src", "main.ts") : root;
        Assert.Equal(new WorkspaceFilePreviewRoute(expected, nested ? target : null),
            WorkspaceFilePreviewRoute.Resolve(target, root, [root]));
    }

    [Fact]
    public async Task NativePreviewNeverTreatsOutsideOrAliasPathsAsAuthorizedText()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-preview-route-");
        try
        {
            var root = temp.CreateSubdirectory("checkout").FullName;
            var similarPrefix = temp.CreateSubdirectory("checkout-other").FullName;
            var outside = Path.Combine(similarPrefix, "text.txt");
            await File.WriteAllTextAsync(outside, "outside fixture");
            var local = Path.Combine(root, "file#1.txt");
            await File.WriteAllTextAsync(local, "approved fixture");
            Assert.Equal(WorkspaceFilePreviewKind.Rejected, WorkspaceFilePreviewRoute.Resolve(outside, root, [root]).Kind);
            Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(outside, root, [root]));
            Assert.Equal(new WorkspaceFilePreviewRoute(WorkspaceFilePreviewKind.File, local),
                WorkspaceFilePreviewRoute.Resolve("file#1.txt", root, [root]));
            Assert.NotNull(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(local, root, [root]));
            Assert.Equal(WorkspaceFilePreviewKind.Rejected,
                WorkspaceFilePreviewRoute.Resolve("https://example.invalid/notes.txt", root, [root]).Kind);
            if (!OperatingSystem.IsWindows())
            {
                var alias = Path.Combine(root, "alias.txt");
                File.CreateSymbolicLink(alias, outside);
                Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(alias, root, [root]));
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
