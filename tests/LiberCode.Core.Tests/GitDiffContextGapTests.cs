using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDiffContextGapTests
{
    [Fact]
    public void FrozenNotesReparseExpandsOnlyTheFiftyTwoMissingLines()
    {
        var first = Notes();
        var second = Notes();
        var previousGap = Assert.Single(GitDiffContextGap.Find(first.Entry));
        var gap = Assert.Single(GitDiffContextGap.Find(second.Entry));
        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(new GitDiffContextGap(4, 5, 52), gap);
        Assert.Equal(previousGap, gap);
        var original = second.Entry.Lines.ToArray();
        var loaded = gap.Read(second.Entry, second.Versions);
        Assert.NotNull(loaded);
        Assert.Equal(Enumerable.Range(5, 52).Select(i => new GitFileDiffLine(i.ToString(), " ", $"line {i}")), loaded);
        Assert.Equal(original, second.Entry.Lines);
    }

    [Fact]
    public void MissingEditsTruncationBinaryAndAmbiguousCoordinatesCannotOfferContext()
    {
        var (entry, versions) = Notes();
        var gap = Assert.Single(GitDiffContextGap.Find(entry));
        Assert.Null((gap with { Count = 53 }).Read(entry, versions));
        foreach (var rejected in new[]
        {
            entry with { OmitsDisplayedLines = true }, entry with { AddedLines = 3 }, entry with { RemovedLines = 1 },
            entry with { IsBinary = true }, entry with { IsGitLink = true }, entry with { Status = "R" },
            entry with { LineCountsUnavailable = true }, entry with { PathIsWorkingDirectoryRelative = true },
            entry with { Lines = [.. entry.Lines, new("4", " ", "backward")] },
            entry with { Lines = [.. entry.Lines, new("2147483648", " ", "overflow")] }
        })
        {
            Assert.Empty(GitDiffContextGap.Find(rejected));
            Assert.Null(gap.Read(rejected, versions));
        }
    }

    [Fact]
    public void StaleHiddenEditChangedBoundaryOrAppendedTailCannotExpand()
    {
        var (entry, versions) = Notes();
        var gap = Assert.Single(GitDiffContextGap.Find(entry));
        Assert.Null(gap.Read(entry, versions with { NewContents = versions.NewContents.Replace("line 30\n", "modified\n") }));
        Assert.Null(gap.Read(entry, versions with { NewContents = versions.NewContents + "extra line\n" }));
        var changedEdges = entry.Lines.ToArray();
        changedEdges[4] = changedEdges[4] with { Content = "not the displayed edge" };
        Assert.Null(gap.Read(entry with { Lines = changedEdges }, versions));
    }

    [Fact]
    public void PriorInsertionShiftsCurrentLineNumbersWithoutChangingSourceText()
    {
        var entry = new GitFileDiffEntry("M", "mixed.txt", 2, 1,
            [new("1", "+", "first"), new("2", " ", "a"), new("5", " ", "d"), new("5", "-", "last"), new("6", "+", "next")]);
        var gap = Assert.Single(GitDiffContextGap.Find(entry));
        var context = gap.Read(entry, new("a\n\n 🙂\nd\nlast\n", "first\na\n\n 🙂\nd\nnext\n"));
        Assert.NotNull(context);
        Assert.Equal(new[] { new GitFileDiffLine("3", " ", ""), new GitFileDiffLine("4", " ", " 🙂") }, context);
    }

    [Fact]
    public void CombinedProjectionStaysWithinTheTrackedPreviewBudget()
    {
        static GitFileDiffEntry TwoGaps(int boundary) => new("M", "caps.txt", 3, 0,
            [new("1", "+", "a"), new("2", " ", "b"), new("123", " ", "c"), new("124", "+", "d"),
             new("125", " ", "e"), new(boundary.ToString(), " ", "f"), new((boundary + 1).ToString(), "+", "g")]);

        var fits = TwoGaps(249);
        Assert.Equal(250, fits.Lines.Count + GitDiffContextGap.Find(fits).Sum(gap => gap.Count));
        Assert.Equal(120, Assert.Single(GitDiffContextGap.Find(TwoGaps(250))).Count);
    }

    private static (GitFileDiffEntry Entry, GitDiffFileVersions Versions) Notes()
    {
        var lines = Enumerable.Range(1, 60).Select(i => $"line {i}").ToArray();
        var original = string.Join('\n', lines) + "\n";
        lines[0] = "changed 1";
        lines[^1] = "changed 60";
        return (new("M", "notes.txt", 2, 2,
            [new("1", "-", "line 1"), new("1", "+", "changed 1"), new("2", " ", "line 2"),
             new("3", " ", "line 3"), new("4", " ", "line 4"), new("57", " ", "line 57"),
             new("58", " ", "line 58"), new("59", " ", "line 59"), new("60", "-", "line 60"),
             new("60", "+", "changed 60")]), new(original, string.Join('\n', lines) + "\n"));
    }
}
