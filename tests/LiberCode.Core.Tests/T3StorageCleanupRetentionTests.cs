using LiberCode.Core.Diagnostics;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3StorageCleanupRetentionTests
{
    [Fact]
    public void RetainsCompleteNewestRunsAndReservesBothCurrentSlots()
    {
        var earlierSegments = new (string File, string Run)[]
        {
            ("old-solo", "001"), ("new-tail", "003"), ("middle-tail", "002"),
            ("new-head", "003"), ("middle-head", "002"),
        };

        // Of five slots, two are reserved for the current run and two are used
        // by the newest old run. One slot cannot retain the next run intact.
        var candidates = LocalDiagnosticLog.SelectRetiredSegments(earlierSegments, retainedSegments: 5);
        Assert.Equal(["middle-tail", "middle-head", "old-solo"], candidates);
    }

    [Fact]
    public void ExactBudgetKeepsTheWholePairWithoutUsingFileSuffixOrder()
    {
        var prior = new[] { ("a-current", "010"), ("z-rotated", "010"), ("y-previous", "009") };

        Assert.Equal(["y-previous"], LocalDiagnosticLog.SelectRetiredSegments(prior, retainedSegments: 4));
        Assert.Empty(LocalDiagnosticLog.SelectRetiredSegments(prior, retainedSegments: 5));
    }
}
