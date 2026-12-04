using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDiffDisplayTests : IDisposable
{
    private readonly DirectoryInfo _checkout = Directory.CreateTempSubdirectory("libercode-diff-display-");

    [Fact]
    public async Task RealGitClassifiesPureRenamesAndBinaryChangesAndPreservesSourceMarkers()
    {
        const string oldName = "旧 文件.cs";
        const string newName = "新 文件.cs";
        await Git("init");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_checkout.FullName, ".disabled-test-hooks"));
        await Git("config", "diff.renames", "false");
        await Git("config", "color.ui", "always");
        await Git("config", "diff.external", Path.Combine(_checkout.FullName, ".must-not-execute"));
        await Git("config", "diff.fixture.textconv", Path.Combine(_checkout.FullName, ".must-not-execute-textconv"));
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, ".gitattributes"), "image.dat diff=fixture\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, oldName), "File kept byte-for-byte.\n");
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "source.cs"), "-- original source marker\n");
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, "image.dat"), [0, 1, 0, 2]);
        await Git("add", "--", ".");
        await Git("commit", "-m", "base");
        await Git("mv", "--", oldName, newName);
        await File.WriteAllTextAsync(Path.Combine(_checkout.FullName, "source.cs"), "++ new source marker\n");
        await File.WriteAllBytesAsync(Path.Combine(_checkout.FullName, "image.dat"), [0, 1, 0, 3]);

        var raw = await new GitWorkspaceService().GetUnifiedDiffAsync(_checkout.FullName);
        var rows = UnifiedDiffParser.Parse(raw);
        var moved = Assert.Single(rows.Where(row => row.Kind == ParsedDiffLineKind.Rename));
        Assert.Equal(oldName, moved.PreviousPath);
        Assert.Equal(newName, moved.Content);
        Assert.Equal("", moved.Prefix);
        var binary = Assert.Single(rows.Where(row => row.Kind == ParsedDiffLineKind.Binary));
        Assert.Contains("image.dat", binary.Content);
        Assert.Equal("", binary.LineNumber);
        Assert.Contains(rows, row => row is { Kind: ParsedDiffLineKind.Source, Prefix: "-", LineNumber: "1", Content: "-- original source marker" });
        Assert.Contains(rows, row => row is { Kind: ParsedDiffLineKind.Source, Prefix: "+", LineNumber: "1", Content: "++ new source marker" });
        Assert.DoesNotContain('\u001b', raw);
        Assert.Single(UnifiedDiffParser.Parse(raw, 1));
    }

    [Fact]
    public void EncodedBinaryPayloadIsNeverRenderedAsSource()
    {
        const string patch = """
            diff --git a/image.dat b/image.dat
            index 321..123 100644
            GIT binary patch
            literal 4
            +encode-not-source
            -encode-not-source
            diff --git a/source b/source
            --- a/source
            +++ b/source
            @@ -1 +1 @@
            -old text
            +new text
            """;
        var parsed = UnifiedDiffParser.Parse(patch);
        Assert.Equal(3, parsed.Count);
        Assert.Equal(ParsedDiffLineKind.Binary, parsed[0].Kind);
        Assert.Contains("image.dat", parsed[0].Content);
        Assert.Equal("old text", parsed[1].Content);
        Assert.Equal("new text", parsed[2].Content);
    }

    private async Task Git(params string[] arguments)
    {
        var result = await ProjectMachine.Local.RunAsync(_checkout.FullName, "git", arguments, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
