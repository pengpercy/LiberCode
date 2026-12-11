using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3WorkspacePaletteSearchTests
{
    [Theory]
    [InlineData("search", "useThreadSearch hook")]
    [InlineData("perf", "fix/sidebar-perf")]
    [InlineData("12", "Upgrade to pnpm12")]
    [InlineData("sch", "Fix JSONSchema parsing")]
    [InlineData("ser", "Fix HTTPServer crash")]
    [InlineData(".ts", "Rename index.ts")]
    [InlineData("搜索", "实现全文搜索")]
    [InlineData("検索", "新しい検索機能")]
    [InlineData("résumé", "Re\u0301sume\u0301")]
    [InlineData("resume", "Re\u0301sume\u0301")]
    [InlineData("don't", "Don’t merge yet")]
    [InlineData("“pull requests”", "Open pull requests")]
    public void MatchesNativeWords(string query, string title) =>
        Assert.True(new ThreadSearchQuery(query).ScorePaletteTerm(title) >= 0);

    [Theory]
    [InlineData("ci", "Decision log")]
    [InlineData("ताब", "किताब सूची")]
    [InlineData("\"pull request\"", "Open pull requests")]
    [InlineData("\"sidebar lag\"", "Fix sidebar lagging")]
    [InlineData("\"sidebar lag\"", "Sidebar scroll lag")]
    [InlineData("\"open शक्\"", "Open शक्\u200Dति")]
    [InlineData("\"open किताब\"", "Open किताबें")]
    [InlineData("fsl", "Fix sidebar lag")]
    [InlineData("cron", "Config cleanup")]
    public void RejectsUnrelatedOrQuotedPartialWords(string query, string title) =>
        Assert.Equal(-1, new ThreadSearchQuery(query).ScorePaletteTerm(title));

    [Theory]
    [InlineData("auth", "Share auth across worktrees", "Authentication cleanup")]
    [InlineData("auth", "Authentication cleanup", "Fix oauth redirect")]
    [InlineData(".ts", "Rename index.ts", "Fix parser.tsx")]
    public void PrefersQualifyingWordBoundaries(string query, string whole, string lesser)
    {
        var search = new ThreadSearchQuery(query);
        Assert.True(search.ScorePaletteTerm(whole) > search.ScorePaletteTerm(lesser));
    }

    [Fact]
    public void JoinedQueryMatchesAdjacentWordsAndHighlightsBothRunsRatherThanInitials()
    {
        var query = new ThreadSearchQuery("fixsid");
        Assert.True(query.ScorePaletteTerm("Fix sidebar lag") >= 0,
            "A joined full word and next prefix match the workspace palette title.");
        Assert.True(query.ScorePaletteTerm("Feature: Fix sidebar lag") >= 0);
        Assert.Equal(-1, query.ScorePaletteTerm("Unrelated work"));
        Assert.Equal([new SearchSpan(0, 3), new SearchSpan(4, 3)], query.PaletteHighlightSpans("Fix sidebar lag"));
        Assert.Equal([new SearchSpan(9, 3), new SearchSpan(13, 3)], query.PaletteHighlightSpans("Feature: Fix sidebar lag"));
        Assert.Equal(-1, new ThreadSearchQuery("fsl").ScorePaletteTerm("Fix sidebar lag"));
        Assert.Equal(-1, new ThreadSearchQuery("\"fixsid\"").ScorePaletteTerm("Fix sidebar lag"));
        Assert.True(query.ScorePaletteTerm("fixsid") > query.ScorePaletteTerm("Fix sidebar lag"));
    }

    [Fact]
    public void HighlightUsesDisplayedSourceOffsetsAndIncludesTheDecomposedAccent()
    {
        Assert.Equal([new SearchSpan(3, 4), new SearchSpan(8, 6)],
            new ThreadSearchQuery("CAFE resume ci").PaletteHighlightSpans("Le Café résumé ci"));
        Assert.Equal([new SearchSpan(3, 5)],
            new ThreadSearchQuery("cafe").PaletteHighlightSpans("Le Cafe\u0301 ouvert"));
    }

    [Theory]
    [InlineData("/Users/theo/code/t3code", "code/t3code")]
    [InlineData("/Users/theo", "")]
    [InlineData("/home/theo/t3code", "t3code")]
    [InlineData("/home/theo", "")]
    [InlineData("/var/home/theo/app", "app")]
    [InlineData("/mnt/c/Users/theo/app", "app")]
    [InlineData("C:\\Users\\theo\\dev\\app\\", "dev/app")]
    [InlineData("/work/acme/clients/api", "work/acme/clients/api")]
    [InlineData("/root/acme/app", "acme/app")]
    [InlineData("/work/../home/theo/app", "")]
    [InlineData("ssh://account@example.test/home/theo/app", "")]
    [InlineData("\\\\server\\share\\alice", "")]
    public void ProjectsExposeOnlyMinimizedPathTerms(string path, string display) =>
        Assert.Equal(display, ThreadSearchQuery.ProjectSearchPathTerm(path));
}
