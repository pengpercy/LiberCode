using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RecordedToolDiffBoundariesTests
{
    // Frozen toolCallDiff.test.ts:81–105 (529b5c962adbb427).
    [Fact]
    public void TruncatedRecordedContentIsCutOnlyAtTheExactTransportSuffix()
    {
        const string workspace = "/synthetic/workspace";
        const string file = "a.ts";
        const string suffix = "\n… output truncated for transport";
        var add = RecordedTruncatedEditPreview.FromText(workspace, file, null, "first\nsecond" + suffix, addedFile: true);
        Assert.NotNull(add);
        Assert.True(add.IsTruncated);
        Assert.Null(add.Before);
        Assert.Null(add.After);
        Assert.NotNull(add.Patch);
        Assert.DoesNotContain("output truncated", add.Patch);
        Assert.Collection(UnifiedDiffParser.Parse(add.Patch),
            row => Assert.Equal(new ParsedDiffLine("1", "+", "first"), row),
            row => Assert.Equal(new ParsedDiffLine("2", "+", "second"), row));

        var after = RecordedTruncatedEditPreview.FromText(workspace, file, null, "content" + suffix, addedFile: false);
        Assert.NotNull(after);
        Assert.True(after.IsTruncated);
        Assert.Null(after.Patch);
        Assert.Null(after.Before);
        Assert.Equal("content", after.After);

        var edit = RecordedTruncatedEditPreview.FromText(workspace, file, "before" + suffix, "after", addedFile: false);
        Assert.NotNull(edit);
        Assert.True(edit.IsTruncated);
        Assert.Null(edit.Patch);
        Assert.Equal("before", edit.Before);
        Assert.Equal("after", edit.After);

        Assert.Null(RecordedTruncatedEditPreview.FromText(workspace, file, null, "body" + suffix + "\n", addedFile: false));
    }

    [Fact]
    public void AlreadyRecordedPatchRowsKeepRenamedPathAndLiteralPayloadSeparate()
    {
        const string oldPath = "old file.ts";
        const string newPath = "new file.ts";
        const string patch = """
            diff --git a/old file.ts b/new file.ts
            rename from old file.ts
            rename to new file.ts
            --- a/old file.ts
            +++ b/new file.ts
            @@ -1 +1 @@
            --- /synthetic/root/before
            +++ /synthetic/root/after
            """;
        var reference = new InlineFileReference(newPath, "/synthetic/root/" + newPath, null, "", "TS");
        var item = new TurnActivityItem("fixture", ActivityKind.FileEdit, oldPath, "", "",
            CommandOutput: patch, ChangedFiles: [reference.FullPath]);

        Assert.Equal(patch, TimelineToolOutput.RetainTail(item.CommandOutput));
        Assert.Same(reference, TimelineToolOutput.MatchReferencedFile(item, [reference]));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(item, []));

        var rows = UnifiedDiffParser.Parse(patch);
        Assert.Collection(rows,
            rename =>
            {
                Assert.Equal(ParsedDiffLineKind.Rename, rename.Kind);
                Assert.Equal(oldPath, rename.PreviousPath);
                Assert.Equal(newPath, rename.Content);
            },
            removed => Assert.Equal(new ParsedDiffLine("1", "-", "-- /synthetic/root/before"), removed),
            added => Assert.Equal(new ParsedDiffLine("1", "+", "++ /synthetic/root/after"), added));
        Assert.Single(rows, line => line.Prefix == "+");
        Assert.Single(rows, line => line.Prefix == "-");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("provider output")]
    [InlineData("--- a/a.ts\n+++ b/a.ts\n@@ -1 +1 @@\n-a\n+b\n")]
    public void DisplayTailDoesNotRewriteSmallRecordedProviderOutput(string? recorded) =>
        Assert.Equal(recorded, TimelineToolOutput.RetainTail(recorded));
}
