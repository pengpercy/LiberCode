using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitReviewAnchorTests
{
    private const string Scope = "verified-checkout-fixture/HEAD-to-working-copy";

    [Fact]
    public async Task RealReadOnlyDiffAnchorsOnlyObservedSidesAndRejectsRefreshedHunk()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var temp = Directory.CreateTempSubdirectory("libercode-review-anchor-");
        try
        {
            const string previous = "旧 side.txt";
            const string current = "新 side.txt";
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, previous), "context\nold text\nlast\n", cancellation.Token);
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, current), "context\nnew text\nlast\n", cancellation.Token);
            var original = await ReadPatch();

            var snapshot = GitReviewSnapshot.Capture(Scope, original);
            Assert.Equal(UnifiedDiffParser.Parse(original), snapshot.Rows);
            Assert.Equal(["context", "old text", "new text", "last"], snapshot.Rows.Select(row => row.Content));
            var old = Assert.IsType<GitReviewAnchor>(snapshot.CaptureRow(1, GitReviewSide.Old));
            var @new = Assert.IsType<GitReviewAnchor>(snapshot.CaptureRow(2, GitReviewSide.New));
            Assert.Equal(2, old.Line);
            Assert.Equal(2, @new.Line);
            Assert.StartsWith("a/" + previous, old.OldFileHeader);
            Assert.StartsWith("b/" + current, @new.NewFileHeader);
            Assert.Null(snapshot.CaptureRow(1, GitReviewSide.New));
            Assert.Null(snapshot.CaptureRow(2, GitReviewSide.Old));
            Assert.Equal("old text", GitReviewSnapshot.Capture(Scope, original).Resolve(old)!.Content);
            Assert.Equal("new text", GitReviewSnapshot.Capture(Scope, original).Resolve(@new)!.Content);
            Assert.Null(GitReviewSnapshot.Capture(Scope, original, maxDisplayedRows: 2).Resolve(@new));

            // The selected text and line number did not change, but the surrounding hunk did.
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, current), "context\nnew text\nchanged last\n", cancellation.Token);
            var refreshed = GitReviewSnapshot.Capture(Scope, await ReadPatch());
            Assert.Contains(refreshed.Rows, row => row is { Prefix: "+", LineNumber: "2", Content: "new text" });
            Assert.Null(refreshed.Resolve(@new));
            Assert.Null(GitReviewSnapshot.Capture("different-checkout", original).Resolve(old));
            Assert.Null(GitReviewSnapshot.Capture(Scope,
                original.Replace(previous, "other-old.txt", StringComparison.Ordinal)).Resolve(@new));

            async Task<string> ReadPatch()
            {
                var result = await ProjectMachine.Local.RunAsync(temp.FullName, "git",
                    ["-c", "core.quotepath=false", "diff", "--no-index", "--no-ext-diff", "--no-textconv", "--color=never",
                     "--src-prefix=a/", "--dst-prefix=b/", "--", previous, current], cancellation.Token);
                Assert.Equal(1, result.ExitCode); // diff found differences, not a repository failure.
                return result.StdOut;
            }
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void MixedCoordinatesUseRequestedSideNeverNearestLine()
    {
        const string patch = """
            diff --git a/example b/example
            --- a/example
            +++ b/example
            @@ -8,2 +12,3 @@ title
             before
            +inserted
             after
            """;
        var snapshot = GitReviewSnapshot.Capture(Scope, patch);
        Assert.Equal(8, snapshot.CaptureRow(0, GitReviewSide.Old)!.Line);
        Assert.Equal(12, snapshot.CaptureRow(0, GitReviewSide.New)!.Line);
        Assert.Null(snapshot.CaptureRow(1, GitReviewSide.Old));
        Assert.Equal(13, snapshot.CaptureRow(1, GitReviewSide.New)!.Line);
        Assert.Equal(9, snapshot.CaptureRow(2, GitReviewSide.Old)!.Line);
        Assert.Equal(14, snapshot.CaptureRow(2, GitReviewSide.New)!.Line);
        var fresh = snapshot.CaptureRow(2, GitReviewSide.New)!;
        Assert.Null(snapshot.Resolve(fresh with { Line = 9 }));
        Assert.Null(snapshot.Resolve(fresh with { Side = (GitReviewSide)99 }));
    }

    [Theory]
    [InlineData("@@ -1 +1,2 @@", "a/file", "b/file")]
    [InlineData("@@ -1 +1 @@@", "a/file", "b/file")]
    [InlineData("@@ -0 +1 @@", "a/file", "b/file")]
    [InlineData("@@ -1 +1 @@", "/dev/null", "b/file")]
    [InlineData("@@ -1 +1 @@", "a/file", "unknown/file")]
    public void MalformedMissingOrTruncatedContextCannotBeAnchored(string hunk, string old, string @new)
    {
        string patch = "diff --git a/file b/file\n--- " + old + "\n+++ " + @new + "\n" + hunk + "\n-old\n+new\n";
        var snapshot = GitReviewSnapshot.Capture(Scope, patch);
        Assert.Equal(2, snapshot.Rows.Count); // Existing display does not need review coordinates.
        Assert.Null(snapshot.CaptureRow(0, GitReviewSide.Old));
        Assert.Null(snapshot.CaptureRow(1, GitReviewSide.New));
    }

    [Fact]
    public void MetadataAndFileBoundariesNeverBorrowCoordinates()
    {
        const string patch = """
            diff --git a/old b/old
            deleted file mode 100644
            --- a/old
            +++ /dev/null
            @@ -1 +0,0 @@
            -removed
            \ No newline at end of file
            diff --git a/empty b/empty
            new file mode 100644
            diff --git a/new b/new
            new file mode 100644
            --- /dev/null
            +++ b/new
            @@ -0,0 +1 @@
            +added
            """;
        var snapshot = GitReviewSnapshot.Capture(Scope, patch);
        Assert.Equal(3, snapshot.Rows.Count);
        Assert.Equal(1, snapshot.CaptureRow(0, GitReviewSide.Old)!.Line);
        Assert.Null(snapshot.CaptureRow(0, GitReviewSide.New));
        Assert.Equal(ParsedDiffLineKind.EmptyAddition, snapshot.Rows[1].Kind);
        Assert.Null(snapshot.CaptureRow(1, GitReviewSide.Old));
        Assert.Null(snapshot.CaptureRow(1, GitReviewSide.New));
        Assert.Null(snapshot.CaptureRow(2, GitReviewSide.Old));
        Assert.Equal(1, snapshot.CaptureRow(2, GitReviewSide.New)!.Line);
    }
}
