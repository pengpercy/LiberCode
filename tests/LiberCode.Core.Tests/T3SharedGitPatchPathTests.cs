using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>T3 packages/shared/src/gitPatchPath.test.ts at 15a3ce8d56336fe98a388f7582830cbb60511b99.</summary>
public sealed class T3SharedGitPatchPathTests
{
    // Upstream "leaves a name a header can carry as itself".
    [Theory]
    [InlineData("src/app.ts")]
    [InlineData("with space.txt")]
    [InlineData("café/résumé.ts")]
    [InlineData("🚀.ts")]
    public void LeavesPrintableNamesAsTheyAre(string name) => Assert.Equal(name, GitPatchPath.Quote(name));

    // Upstream "is the name that went in: %j" (three cases).
    [Theory]
    [InlineData("with space.txt")]
    [InlineData("café/résumé.ts")]
    [InlineData("quo\"te.txt")]
    public void HeaderRoundTripsEvenWhenAParserRemovedQuotes(string name)
    {
        var header = GitPatchPath.Quote(name);
        Assert.Equal(name, GitPatchPath.Unquote(header));
        Assert.Equal(name, GitPatchPath.Unquote(header.StartsWith('"') ? header[1..^1] : header));
    }

    // Upstream "reads the octal escapes a host with core.quotePath on writes".
    [Theory]
    [InlineData("\"caf\\303\\251/r\\303\\251sum\\303\\251.ts\"", "café/résumé.ts")]
    [InlineData("\"\\360\\237\\232\\200.ts\"", "🚀.ts")]
    public void ReassemblesEscapedBytesAsUtf8(string path, string expected) =>
        Assert.Equal(expected, GitPatchPath.Unquote(path));

    // Upstream "is read for the escapes it still carries".
    [Theory]
    [InlineData("tab\\tfile.txt", "tab\tfile.txt")]
    [InlineData("caf\\303\\251.ts", "café.ts")]
    public void UnescapesTokenAfterQuotesWereAlreadyStripped(string encoded, string expected) =>
        Assert.Equal(expected, GitPatchPath.Unquote(encoded));

    [Theory]
    [InlineData("\"escaped\\tfile.txt\"")]
    [InlineData("\"invalid\\qfile.txt\"")]
    [InlineData("\"invalid\\377file.txt\"")]
    public void InspectorDoesNotMisrepresentMalformedOrNonprintingNames(string token) =>
        Assert.Equal(token, GitPatchPath.ForDisplay(token));

    // Native product integration: inspector receives Git-quoted Unicode paths
    // across both rename and single-file metadata. Text is not fed back to Git.
    [Fact]
    public void InspectorDecodesPrintableUtf8ButDoesNotRenderEscapedControlCharacters()
    {
        const string patch = """
            diff --git "a/caf\303\251/r\303\251sum\303\251.ts" "b/\360\237\232\200.ts"
            similarity index 100%
            rename from "caf\303\251/r\303\251sum\303\251.ts"
            rename to "\360\237\232\200.ts"
            diff --git "a/caf\303\251.txt" "b/caf\303\251.txt"
            new file mode 100644
            index 0000000..e69de29
            diff --git "a/escaped\tfile.txt" "b/escaped\tfile.txt"
            new file mode 100644
            index 0000000..e69de29
            """;
        Assert.Collection(UnifiedDiffParser.Parse(patch),
            row => Assert.Equal(new ParsedDiffLine("", "", "🚀.ts", ParsedDiffLineKind.Rename, "café/résumé.ts"), row),
            row => Assert.Equal(new ParsedDiffLine("", "", "café.txt", ParsedDiffLineKind.EmptyAddition), row),
            row => Assert.Equal(new ParsedDiffLine("", "", "\"escaped\\tfile.txt\"", ParsedDiffLineKind.EmptyAddition), row));
    }
}
