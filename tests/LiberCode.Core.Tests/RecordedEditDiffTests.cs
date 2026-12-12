using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RecordedEditDiffTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "absent-recorded-workspace");

    [Fact]
    public void CompletedEditCountsOnlyTheInsertionAndRetainsAFileNameWithSpaces()
    {
        var diff = RecordedEditDiff.FromSnippets(Root, Path.Combine(Root, "src", "file with spaces.ts"),
            "  validateRetries();\n  return options;",
            "  validateRetries();\n  validateAllowance();\n  return options;");
        Assert.NotNull(diff);
        Assert.StartsWith("--- a/src/file with spaces.ts\n+++ b/src/file with spaces.ts\n", diff.Patch);
        Assert.Equal((1, 0), (diff.Added, diff.Removed));
        var rows = UnifiedDiffParser.Parse(diff.Patch);
        Assert.Equal([" ", "+", " "], rows.Select(row => row.Prefix));
        Assert.Equal("  validateAllowance();", rows[1].Content);
    }

    [Fact]
    public void RepeatedLinesAndHeaderLikeSourceRemainLiteral()
    {
        var diff = RecordedEditDiff.FromSnippets(Root, "a.ts", "same\r\n-- before\r\nsame\r\n", "same\n++ after\nsame\n");
        Assert.NotNull(diff);
        Assert.Equal((1, 1), (diff.Added, diff.Removed));
        Assert.Equal(["same", "-- before", "++ after", "same"],
            UnifiedDiffParser.Parse(diff.Patch).Select(line => line.Content));
    }

    [Theory]
    [InlineData(null, "after")]
    [InlineData("before", null)]
    [InlineData("", "after")]
    [InlineData("before", "")]
    [InlineData("same", "same")]
    [InlineData("binary\0", "after")]
    [InlineData("before\n… output truncated for transport", "after")]
    [InlineData("before", "…\nafter")]
    public void MissingTruncatedAndUnchangedEvidenceDoesNotInventADiff(string? before, string? after) =>
        Assert.Null(RecordedEditDiff.FromSnippets(Root, "src/a.ts", before, after));

    [Fact]
    public void AmbiguousPathsAndExcessiveInputAreNotProjected()
    {
        foreach (var path in new[] { "../outside", "src/../other", "a\nb", "https://example.invalid/a", @"\\server\share" })
            Assert.Null(RecordedEditDiff.FromSnippets(Root, path, "before", "after"));
        Assert.Null(RecordedEditDiff.FromSnippets(Root, "a.ts", new string('a', 16385), "after"));
        Assert.Null(RecordedEditDiff.FromSnippets(Root, "a.ts", "before", string.Concat(Enumerable.Repeat("a\n", 161))));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("rejected")]
    [InlineData("failed")]
    public void UnconfirmedMuseEditNeverCarriesAnAppliedChange(string status)
    {
        using var json = JsonDocument.Parse($$"""
            {"kind":"toolCall","tool":"edit","status":"{{status}}",
             "args":"{\"file_path\":\"a.ts\",\"old_string\":\"before\",\"new_string\":\"after\"}"}
            """);
        var evt = Assert.IsType<ProviderStreamEvent>(ProviderSetup.PresentMuseItem(json.RootElement, "id"));
        Assert.Null(evt.NativeFileChange);
        Assert.Equal(ActivityKind.FileEdit, evt.Activity);
    }

    [Fact]
    public void OnlyTheExactCompletedToolCanOwnItsPreview()
    {
        var projection = new ToolActivityProjection();
        var rows = new List<TurnActivityItem>();
        var item = new TurnActivityItem("display", ActivityKind.FileEdit, "a.ts", "", "");
        projection.Apply(rows, item, "first", "edit", completed: false);
        projection.Apply(rows, item with { Id = "display2" }, "second", "edit", completed: true);
        Assert.Null(projection.CompletedIndex("first"));
        Assert.Null(projection.CompletedIndex(null));
        Assert.Null(projection.CompletedIndex("foreign"));
        Assert.Equal(1, projection.CompletedIndex("second"));
        projection.Apply(rows, item, "first", "edit", completed: true);
        Assert.Equal(0, projection.CompletedIndex("first"));
    }
}
