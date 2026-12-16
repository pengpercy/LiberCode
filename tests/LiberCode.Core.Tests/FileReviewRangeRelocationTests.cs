using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class FileReviewRangeRelocationTests
{
    [Fact]
    public void RelocatesExactUniqueSevenThroughSixteenAfterFourPrecedingRows()
    {
        var rows = Rows(24);
        var before = Join(rows);
        var after = Join(rows.Take(6).Concat(new[] { "insert a", "insert b", "insert c", "insert d" }).Concat(rows.Skip(6)));
        Assert.Equal((11, 20), FileReviewRangeRelocation.Relocate(before, after, 7, 16)!.Value);
        Assert.Equal(rows.Skip(6).Take(10), after.Split('\n').Skip(10).Take(10));
        Assert.Equal((7, 16), FileReviewRangeRelocation.Relocate(before, before, 7, 16)!.Value);
    }

    [Fact]
    public void RejectsAmbiguousEditedOutOfRangeOrNonPrecedingChanges()
    {
        var rows = Rows(24);
        var before = Join(rows);
        var duplicate = Join(rows.Take(6).Concat(rows.Skip(6).Take(10)).Concat(rows.Skip(6)));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, duplicate, 7, 16));
        Assert.Null(FileReviewRangeRelocation.Relocate(duplicate, duplicate, 7, 16));
        var changed = rows.ToArray();
        changed[10] = "replaced selected row";
        Assert.Null(FileReviewRangeRelocation.Relocate(before, Join(new[] { "insert" }.Concat(changed)), 7, 16));
        changed = rows.ToArray();
        changed[22] = "replacement outside the selected range";
        Assert.Null(FileReviewRangeRelocation.Relocate(before, Join(new[] { "insert" }.Concat(changed)), 7, 16));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, Join(rows.Append("insert after")), 7, 16));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, before, 0, 16));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, before, 16, 7));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, before, 7, 25));
        Assert.Null(FileReviewRangeRelocation.Relocate(before, Join(Rows(201)), 7, 16));
    }

    private static string[] Rows(int count) => Enumerable.Range(1, count).Select(i => $"source row {i:00}").ToArray();
    private static string Join(IEnumerable<string> rows) => string.Join('\n', rows) + "\n";
}
