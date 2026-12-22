using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProjectFileNameScopedPrefixTests
{
    [Theory]
    [InlineData("src/api/ca", "src/api/cache.ts", true)]
    [InlineData("src/api/CA", "src/api/cache.ts", true)]
    [InlineData("src/api/cce", "src/api/cache.ts", false)]
    [InlineData("src/api/", "src/api/abc.ts", true)]
    [InlineData("src/api/", "src/api/deep/cache.ts", false)]
    [InlineData("src/api/ca", "src/api-v2/cache.ts", false)]
    [InlineData("src/api/ca", "vendor/src/api/cache.ts", false)]
    [InlineData("src/api/ca", "SRC/api/cache.ts", false)]
    [InlineData("Feature Notes/ca", "Feature Notes/card.md", true)]
    public void MatchesOnlyAlreadyAdmittedDirectFilesUnderTheExactRelativeParent(string query, string path, bool expected)
    {
        var search = new ProjectFileNameSearch(query);
        Assert.True(search.HasScopedDirectoryPrefix);
        Assert.False(search.RejectedScopedDirectoryPrefix);
        Assert.Equal(expected, search.MatchesScopedRelativeFile(path));
    }

    [Theory]
    [InlineData("/src/file")]
    [InlineData("~/src/file")]
    [InlineData("~person/src/file")]
    [InlineData("src/../file")]
    [InlineData("src/./file")]
    [InlineData("src//file")]
    [InlineData("src/..")]
    [InlineData("..")]
    [InlineData("C:/")]
    [InlineData("./src/file")]
    [InlineData(@"C:\src\file")]
    [InlineData(@"\\server\share\file")]
    [InlineData("https://host/file")]
    public void UnsupportedPathLikeInputDoesNotEnterScopedFileMatching(string text)
    {
        var search = new ProjectFileNameSearch(text);
        Assert.True(search.RejectedScopedDirectoryPrefix);
        Assert.False(search.HasScopedDirectoryPrefix);
        Assert.False(search.MatchesScopedRelativeFile("src/file"));
    }

    [Fact]
    public void ScansOnlyExactAdmittedAncestorsAndTheRequestedDirectory()
    {
        var scoped = new ProjectFileNameSearch("src/api/ca");
        Assert.True(scoped.CanScanDirectoryForScopedPrefix("src"));
        Assert.True(scoped.CanScanDirectoryForScopedPrefix("src/api"));
        Assert.False(scoped.CanScanDirectoryForScopedPrefix("src-a"));
        Assert.False(scoped.CanScanDirectoryForScopedPrefix("src/api/deep"));
        Assert.False(scoped.CanScanDirectoryForScopedPrefix("other/src/api"));
        var bare = new ProjectFileNameSearch("nstd");
        Assert.True(bare.CanScanDirectoryForScopedPrefix("other"));
        Assert.True(bare.Matches("nested.ts"));
        Assert.False(bare.RejectedScopedDirectoryPrefix);
        foreach (var ordinaryName in new[] { "a:report.md", @"my\notes.txt", "C:file" })
        {
            var literal = new ProjectFileNameSearch(ordinaryName);
            Assert.False(literal.HasScopedDirectoryPrefix);
            Assert.False(literal.RejectedScopedDirectoryPrefix);
            Assert.True(literal.Matches(ordinaryName));
        }
        var filter = new ProjectFileNameSearch("*.ts !/src/");
        Assert.True(filter.HasFilePathFilters);
        Assert.False(filter.RejectedScopedDirectoryPrefix);
        Assert.True(filter.MatchesFilteredRelativeFile("other/api/cache.ts"));
    }
}
