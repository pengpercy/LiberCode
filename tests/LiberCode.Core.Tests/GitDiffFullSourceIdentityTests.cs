using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDiffFullSourceIdentityTests
{
    [Fact]
    public void ValidatesRemovedAndInsertedRowsAtIndependentCoordinates()
    {
        GitFileDiffLine[] rows = [new("2", "-", "discard"), new("3", "+", "insert"),
            new("4", "+", "insert again"), new("5", "-", "tail edit"), new("6", "+", "replace")];
        var before = "same\r\ndiscard\r\nunchanged\r\nkeep\r\ntail edit\r\n";
        var after = "same\nunchanged\ninsert\ninsert again\nkeep\nreplace\n";
        Assert.True(GitDiffFullSourceIdentity.Matches(new(before, after), rows, 2, 3));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after.Replace("insert\n", "edited\n")), rows, 2, 3));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after + "unreviewed tail\n"), rows, 2, 3));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after.Replace("unchanged", "now changed")), rows, 2, 3));
    }

    [Fact]
    public void DoesNotGuessMissingOrDuplicatedEditCoordinatesOrUnchangedEndOfFile()
    {
        GitFileDiffLine missing = new("1", "-", "before");
        GitFileDiffLine added = new("1", "+", "after");
        var before = "before\nuntouched\n";
        var after = "after\nuntouched\n";
        Assert.True(GitDiffFullSourceIdentity.Matches(new(before, after), [missing, added], 1, 1));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after), [missing], 1, 1));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after), [missing, missing, added], 1, 1));
        Assert.False(GitDiffFullSourceIdentity.Matches(new(before, after.TrimEnd('\n')), [missing, added], 1, 1));
    }
}
