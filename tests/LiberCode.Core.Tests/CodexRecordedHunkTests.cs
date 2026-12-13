using System.Text.Json;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexRecordedHunkTests
{
    private const string Hunk = "@@ -1 +1 @@\n-before\n+after\n";
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "absent-recorded-hunk");

    [Theory]
    [InlineData(null)]
    [InlineData("new.ts")]
    public void CompletedUpdatePreservesExactlyOneRecordedPair(string? destination)
    {
        var evt = Project(JsonSerializer.Serialize(destination));
        Assert.Null(evt.Detail);
        Assert.Equal("old.ts", evt.Text);
        var update = Assert.IsType<ProviderNativeFileChange>(evt.NativeFileChange);
        Assert.Equal(ProviderNativeFileOperation.Update, update.Operation);
        Assert.Equal(destination, update.MovePath);
        Assert.Equal(Hunk, update.Patch);
        Assert.Null(update.OldText);
        Assert.Null(update.NewText);
        var diff = RecordedEditDiff.FromHunks(Root, update.File, update.MovePath, update.Patch!);
        Assert.NotNull(diff);
        Assert.False(diff.IsWholeFile);
        Assert.Equal((1, 1), (diff.Added, diff.Removed));
        var name = destination ?? "old.ts";
        Assert.Equal($"diff --git \"a/old.ts\" \"b/{name}\"\n--- \"a/old.ts\"\n+++ \"b/{name}\"\n{Hunk}", diff.Patch);
        Assert.Collection(UnifiedDiffParser.Parse(diff.Patch),
            old => Assert.Equal(new ParsedDiffLine("1", "-", "before"), old),
            current => Assert.Equal(new ParsedDiffLine("1", "+", "after"), current));
    }

    [Fact]
    public void MultipleCompleteHunksKeepContextPseudoHeadersAndEndMarkers()
    {
        const string hunks = "@@ -0,0 +1 @@\r\n+top\r\n@@ -3,2 +4,2 @@ title\n same\n" +
            "--- a/other\n\\ No newline at end of file\n+++ b/other\n\\ No newline at end of file\n";
        var diff = RecordedEditDiff.FromHunks(Root, Path.Combine(Root, "old file.ts"), "src/new file.ts", hunks);
        Assert.NotNull(diff);
        Assert.EndsWith("--- \"a/old file.ts\"\n+++ \"b/src/new file.ts\"\n" + hunks, diff.Patch);
        Assert.Equal((2, 1), (diff.Added, diff.Removed));
        Assert.Equal(["top", "same", "-- a/other", "++ b/other"],
            UnifiedDiffParser.Parse(diff.Patch).Select(line => line.Content));
    }

    [Theory]
    [InlineData("@@ -0 +1 @@\n-a\n+b\n")]
    [InlineData("@@ -2147483647,2 +2147483647,2 @@\n same\n-a\n+b\n")]
    [InlineData("@@ -1 +1 @@\n same\n")]
    [InlineData("@@ -1 +1 @@\n-before\n")]
    [InlineData("@@ -1 +1 @@\n-before\n+after\n+extra\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n@@ -1 +1 @@\n-a\n+b\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n@@ -3 +4 @@\n-a\n+b\n")]
    [InlineData("@@ -1,2 +1 @@\n-a\n\\ No newline at end of file\n-b\n+c\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n\\ No newline at end of file\n@@ -2 +2 @@\n-a\n+b\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n… output truncated for transport")]
    [InlineData("@@ -1 +1 @@\n-a\n+\0b\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+\u001bb\n")]
    [InlineData("--- a/other\n+++ b/other\n@@ -1 +1 @@\n-a\n+b\n")]
    public void IncompleteOrAmbiguousRowsNeverShowStats(string hunks) =>
        Assert.Null(RecordedEditDiff.FromHunks(Root, "old.ts", null, hunks));

    [Fact]
    public void InvalidMovesDoNotFallBackToTheOldName()
    {
        foreach (var bad in new[] { "\"\"", "false", "{}", "[]", "\"\\u0001new.ts\"", "\"\\ud800\"", JsonSerializer.Serialize(new string('x', 4097)) })
            Assert.Null(Project(bad).NativeFileChange);
        foreach (var path in new[] { "../outside.ts", "unsafe/../here.ts", "https://example.invalid", "\u202Eevil.ts" })
        {
            Assert.Null(RecordedEditDiff.FromHunks(Root, path, "new.ts", Hunk));
            Assert.Null(RecordedEditDiff.FromHunks(Root, "old.ts", path, Hunk));
        }
        Assert.Null(RecordedEditDiff.FromHunks(Root, "old.ts", null, Hunk + new string('a', 16385)));
        Assert.Null(RecordedEditDiff.FromHunks(Root, "old.ts", null, "@@ -0,0 +1,160 @@\n" + string.Concat(Enumerable.Repeat("+a\n", 160))));
    }

    [Fact]
    public void RequiresTheCompletedSingleUpdateWithAnIdentity()
    {
        Assert.Null(Project("null", method: "item/started").NativeFileChange);
        Assert.Null(Project("null", id: "").NativeFileChange);
        Assert.Null(Project("null", status: "failed").NativeFileChange);
        Assert.Null(Project("null", duplicate: true).NativeFileChange);
    }

    private static ProviderStreamEvent Project(string target, string method = "item/completed", string status = "completed",
        string id = "update", bool duplicate = false)
    {
        var change = $$"""{"path":"old.ts","kind":{"type":"update","move_path":{{target}} },"diff":{{JsonSerializer.Serialize(Hunk)}} }""";
        var changes = duplicate ? change + "," + change : change;
        using var document = JsonDocument.Parse($$"""
            {"threadId":"local","turnId":"one","item":{"id":"{{id}}","type":"fileChange","status":"{{status}}",
              "changes":[{{changes}}] } }
            """);
        return Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification(method, document.RootElement, new()));
    }
}
