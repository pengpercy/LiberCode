using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeDiffRenderingTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" section title -120 +400,7")]
    public void PreservesBothCheckpointSourceNumbersWithoutReadingTheSectionTitle(string title)
    {
        var patch = string.Join('\n', "diff --git a/example.ts b/example.ts",
            "--- a/example.ts", "+++ b/example.ts", "@@ -48,1 +48,1 @@" + title, "-before", "+after");
        Assert.Collection(UnifiedDiffParser.Parse(patch),
            row => Assert.Equal(new ParsedDiffLine("48", "-", "before"), row),
            row => Assert.Equal(new ParsedDiffLine("48", "+", "after"), row));
    }

    [Fact]
    public void KeepsNonContiguousHunkLineNumbersWhileShowingLiteralWhitespace()
    {
        var patch = string.Join('\n', "diff --git a/example.ts b/example.ts",
            "--- a/example.ts", "+++ b/example.ts",
            "@@ -48,4 +48,4 @@ example -12 +170", " context", "-  before\t", "+\tafter", " context", " context",
            "@@ -80,3 +80,4 @@ another -1 +99", " context", "+added", " context", " context");
        Assert.Equal(new (string Line, string Marker, string Source)[]
        {
            ("48", " ", "context"), ("49", "-", "  before\t"), ("49", "+", "\tafter"),
            ("50", " ", "context"), ("51", " ", "context"), ("80", " ", "context"),
            ("81", "+", "added"), ("82", " ", "context"), ("83", " ", "context")
        }, UnifiedDiffParser.Parse(patch).Select(row => (row.LineNumber, row.Prefix, row.Content)));
    }

    [Fact]
    public void PreservesBothRepositoryRelativeNamesOnChangedRename()
    {
        const string patch = """
            diff --git a/a/before.ts b/b/after.ts
            similarity index 50%
            rename from a/before.ts
            rename to b/after.ts
            --- a/a/before.ts
            +++ b/b/after.ts
            @@ -1 +1 @@
            -before
            +after
            """;
        Assert.Collection(UnifiedDiffParser.Parse(patch),
            row => Assert.Equal(new ParsedDiffLine("", "", "b/after.ts", ParsedDiffLineKind.Rename, "a/before.ts"), row),
            row => Assert.Equal(new ParsedDiffLine("1", "-", "before"), row),
            row => Assert.Equal(new ParsedDiffLine("1", "+", "after"), row));
    }
}
