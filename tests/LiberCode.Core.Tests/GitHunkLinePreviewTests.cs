using System.Text;
using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitHunkLinePreviewTests
{
    [Fact]
    public void AllThreeFrozenHunkMarkersPreserveWholeEmojiAndCountOmittedUnits()
    {
        // T3 packages/source-control-core/src/server/diffFileRevisions.test.ts:15-28.
        const string header = "diff --git a/a.txt b/a.txt\n@@ -1,3 +1,3 @@\n";
        var prefix = new string('a', 999);
        var source = prefix + "😀z";
        string[] markers = ["+", "-", " "];
        var output = header + string.Concat(markers.Select(marker => Render(marker, source) + "\n"));
        var expected = header + string.Concat(markers.Select(marker => marker + prefix + " …[3 more characters]\n"));
        Assert.Equal(expected, output);
        Assert.Equal(output, new UTF8Encoding(false, true).GetString(Encoding.UTF8.GetBytes(output)));
        Assert.Equal(prefix + "😀z", source);
    }

    [Fact]
    public void ExactLimitFitsAndLaterEmojiAreNotSplit()
    {
        var fits = new string('a', 998) + "😀";
        Assert.Equal("+" + fits, Render("+", fits));
        Assert.Equal("-" + fits + " …[1 more characters]", Render("-", fits + "!"));
        Assert.Equal(" " + fits + " …[10,001 more characters]", Render(" ", fits + new string('a', 10001)));
        Assert.Equal(new GitHunkLinePreview(1000, 1), GitHunkLinePreview.Measure("+", fits + "!\r"));
        Assert.Equal(new GitHunkLinePreview(1001, 0), GitHunkLinePreview.Measure("+", fits + "\r"));
    }

    [Fact]
    public void NonBodyMetadataAndShortSourceRemainLiteral()
    {
        var path = new string('z', 4000);
        foreach (var marker in new[] { "diff --git ", "@@", "+++", "---", "" })
            Assert.Equal(marker + path, Render(marker, path));
        Assert.Equal("+…[3 more characters]", Render("+", "…[3 more characters]"));
        Assert.Equal("-", Render("-", ""));
    }

    [Fact]
    public void WholeLineClipboardBudgetIsBytesNotUtf16Length()
    {
        const int mib = 1024 * 1024;
        Assert.True(GitHunkLinePreview.FitsClipboard(new string('a', mib)));
        Assert.False(GitHunkLinePreview.FitsClipboard(new string('a', mib + 1)));
        var twoBytes = new string('é', mib / 2);
        Assert.True(GitHunkLinePreview.FitsClipboard(twoBytes));
        Assert.False(GitHunkLinePreview.FitsClipboard(twoBytes + "x"));
    }

    private static string Render(string marker, string source)
    {
        var bounds = GitHunkLinePreview.Measure(marker, source);
        var note = bounds.FormatNote();
        return marker + source[..bounds.VisibleLength] + (note.Length == 0 ? "" : " " + note);
    }
}
