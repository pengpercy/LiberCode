using System.Text;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspaceFileSystemBoundaryTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-workspace-read-");

    [Fact]
    public async Task LocalEnumerationUsesFileSystemKindsRatherThanExtensions()
    {
        var root = _temp.CreateSubdirectory("workspace");
        var extensionless = Path.Combine(root.FullName, "custom-name");
        var dotfile = Path.Combine(root.FullName, ".npmrc");
        var dottedFolder = root.CreateSubdirectory("folder.ts");
        var nested = Path.Combine(dottedFolder.FullName, "nested");
        var missing = Path.Combine(root.FullName, "missing");
        await File.WriteAllTextAsync(extensionless, "hello");
        await File.WriteAllTextAsync(dotfile, "registry=test");
        await File.WriteAllTextAsync(nested, "nested");

        var files = await ProjectWorkspace.ListFilesAsync(root.FullName, settings: null);
        Assert.Equal(new[] { extensionless, dotfile, nested }.OrderBy(path => path, ProjectWorkspace.PathComparer), files);
        Assert.NotNull(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(extensionless, root.FullName, [root.FullName]));
        Assert.NotNull(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(dotfile, root.FullName, [root.FullName]));
        Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(dottedFolder.FullName, root.FullName, [root.FullName]));
        Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(missing, root.FullName, [root.FullName]));
    }

    [Fact]
    public async Task RelativeUtf8AndExactSpacingResolveToVerifiedLocalFiles()
    {
        var root = _temp.CreateSubdirectory("workspace");
        root.CreateSubdirectory("src");
        const string content = "export const answer = 42;\n";
        var names = OperatingSystem.IsWindows()
            ? new[] { Path.Combine("src", "index.ts"), " report.txt" }
            : new[] { Path.Combine("src", "index.ts"), " report.txt", "report.txt ", "\treport.txt\t", " " };
        foreach (var relative in names)
        {
            // Whitespace-only and control-character targets are intentionally not native file links.
            if (string.IsNullOrWhiteSpace(relative) || relative.Any(char.IsControl))
            {
                Assert.Equal(WorkspaceFilePreviewKind.Rejected,
                    WorkspaceFilePreviewRoute.Resolve(relative, root.FullName, [root.FullName]).Kind);
                continue;
            }
            var full = Path.Combine(root.FullName, relative);
            await File.WriteAllTextAsync(full, content);
            var route = WorkspaceFilePreviewRoute.Resolve(relative, root.FullName, [root.FullName]);
            Assert.Equal(new WorkspaceFilePreviewRoute(WorkspaceFilePreviewKind.File, full), route);
            Assert.NotNull(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(full, root.FullName, [root.FullName]));
            var input = await File.ReadAllBytesAsync(full);
            Assert.Equal(26, input.Length);
            Assert.Equal(new DecodedPreviewText(content, false), PreviewTextDecoder.Decode(input));
        }
        Assert.Equal(new DecodedPreviewText(content, false),
            PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes("\uFEFF" + content)));
    }

    [Fact]
    public void NativeBoundedDecoderDropsTrailingFragmentAtItsActualByteLimit()
    {
        var cap = PreviewTextDecoder.MaximumBytes;
        Assert.Equal(1024 * 1024, cap);
        var bytes = new byte[cap + 2];
        bytes.AsSpan(0, cap - 1).Fill((byte)'a');
        "€"u8.CopyTo(bytes.AsSpan(cap - 1));
        var result = PreviewTextDecoder.Decode(bytes);
        Assert.True(result.Truncated);
        Assert.Equal(new string('a', cap - 1), result.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeDecoderRejectsUnambiguousBinaryOrInvalidEncodingWithoutDisplayingTheInput(bool isBinary)
    {
        byte[] bytes = isBinary ? [(byte)'a', 0, (byte)'b'] : [0x63, 0x61, 0x66, 0xe9];
        var error = Assert.Throws<InvalidDataException>(() => PreviewTextDecoder.Decode(bytes));
        Assert.Contains(isBinary ? "binary" : "UTF-8", error.Message);
        Assert.DoesNotContain("caf", error.Message);
    }

    [Theory]
    [InlineData("//workspace.invalid/share/notes.txt")]
    [InlineData(@"\\workspace.invalid\share\notes.txt")]
    public async Task NativeUncShapeIsRejectedLexicallyWithoutResolvingAFile(string input)
    {
        var root = _temp.CreateSubdirectory("workspace").FullName;
        Assert.Equal(new WorkspaceFilePreviewRoute(WorkspaceFilePreviewKind.Rejected),
            WorkspaceFilePreviewRoute.Resolve(input, root, [root]));
        Assert.Null(await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(input, root, [root]));
        Assert.Equal(WorkspaceFilePreviewKind.Rejected,
            WorkspaceFilePreviewRoute.Resolve("notes.txt", input, [input]).Kind);
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
