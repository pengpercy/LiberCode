using System.Text;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectContentSearchTests
{
    [Theory]
    [InlineData("needle", true)]
    [InlineData("NEEDLE", false)]
    public async Task FindsOnlyLiteralWholeWordsInRealWorkspace(string query, bool matchCase)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }
        var root = Directory.CreateTempSubdirectory("libercode-content-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "words.ts"), "needleSuffix\nneedle, needle.\néneedle\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "notes.md"), "needle *.ts\n");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "fold.txt"), "ſ\ns\nK\nk\n");
            var unicode = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("wörldé\n", 150)) +
                "wörld\nWöRLD “wörld”\nWÖRLD\nwörld²\n²");
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "unicode.txt"),
                [..unicode, 0xff, 0x0a, 0xff, .."wörld"u8.ToArray(), 0xe2, 0x82, 0x0a]);
            var result = await ProjectContentSearch.SearchAsync(root.FullName, query, matchCase, wholeWord: true);
            Assert.False(result.RootUnavailable);
            Assert.False(result.IsIncomplete);
            Assert.Equal(["notes.md:1:0-6", "words.ts:2:0-6,8-14"], result.Matches
                .Select(hit => $"{hit.RelativePath}:{hit.LineNumber}:{string.Join(",", hit.Ranges.Select(range => $"{range.Start}-{range.End}"))}"));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RefusesSymlinksAndGitMetadata()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }
        var root = Directory.CreateTempSubdirectory("libercode-content-");
        var outside = Directory.CreateTempSubdirectory("libercode-content-outside-");
        try
        {
            var secret = Path.Combine(outside.FullName, "secret.txt");
            await File.WriteAllTextAsync(secret, "needle");
            File.CreateSymbolicLink(Path.Combine(root.FullName, "outside.txt"), secret);
            Directory.CreateSymbolicLink(Path.Combine(root.FullName, "outside"), outside.FullName);
            await File.WriteAllTextAsync(Path.Combine(root.CreateSubdirectory(".git").FullName, "metadata"), "needle");
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "needle", true, true);
            Assert.False(result.RootUnavailable);
            Assert.Empty(result.Matches);
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OpensOnlyAnUnchangedSecureSnapshot()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.False(ProjectContentSearch.IsSupported);
            return;
        }

        var root = Directory.CreateTempSubdirectory("libercode-content-verified-");
        var outside = Directory.CreateTempSubdirectory("libercode-content-outside-");
        try
        {
            const string original = "header\nneedle, needle.\n";
            var target = Path.Combine(root.FullName, "notes.md");
            await File.WriteAllTextAsync(target, original);
            var result = await ProjectContentSearch.SearchAsync(root.FullName, "needle", true, true);
            var match = Assert.Single(result.Matches);
            var snapshot = Assert.IsType<VerifiedProjectContentPreview>(
                await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
            Assert.Equal(target, snapshot.FullPath);
            Assert.Equal(original, snapshot.Text);

            // A different current file cannot be opened using a stale hit.
            await File.WriteAllTextAsync(target, "header\nneedle, needle!\n");
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
            File.Delete(target);

            // Identical bytes at an external destination still do not authorize following it.
            var outsideFile = Path.Combine(outside.FullName, "notes.md");
            await File.WriteAllTextAsync(outsideFile, original);
            File.CreateSymbolicLink(target, outsideFile);
            Assert.Null(await ProjectContentSearch.OpenVerifiedPreviewAsync(root.FullName, match));
        }
        finally
        {
            root.Delete(recursive: true);
            outside.Delete(recursive: true);
        }
    }
}
