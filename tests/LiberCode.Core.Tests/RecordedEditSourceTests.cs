using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RecordedEditSourceTests
{
    [Fact]
    public void NestedWorkspaceUsesOnlyTheExactAuthorizedFile()
    {
        var repo = Path.Combine(Path.GetTempPath(), "repo");
        var project = Path.Combine(repo, "apps", "web");
        var file = new InlineFileReference("a.ts", Path.Combine(project, "src", "a.ts"), null, "", "TS");
        var other = file with { FullPath = Path.Combine(repo, "src", "a.ts") };
        var source = Assert.IsType<RecordedEditSource>(RecordedEditSource.FromActivity(project, "src/a.ts"));
        Assert.Equal("src/a.ts", source.Label);
        Assert.Same(file, source.Match([other, file]));
        Assert.Equal(source.Label, RecordedEditSource.FromActivity(project, file.FullPath)?.Label);
        Assert.Null(RecordedEditSource.FromActivity(project, other.FullPath));
        Assert.Null(source.Match([]));
        Assert.Null(source.Match([other]));
        Assert.Null(source.Match([file with { FullPath = "src/a.ts" }]));
        Assert.Null(source.Match([file with { FileName = "other.ts" }]));
        Assert.Null(source.Match([file, file with { LineRange = "9" }]));
    }

    [Fact]
    public void RecordedLabelsCannotSmuggleAnotherRoute()
    {
        var project = Path.Combine(Path.GetTempPath(), "repo", "apps", "web");
        foreach (var label in new[] { "../src/a.ts", "src/../a.ts", "./src/a.ts", "src//a.ts", @"src\a.ts",
            "src/a.ts\n+++ other", "src/\u202ea.ts", "//share/etc", "https://example.invalid/a.ts", "file:///tmp/a.ts", "" })
            Assert.Null(RecordedEditSource.FromActivity(project, label));
    }
}
