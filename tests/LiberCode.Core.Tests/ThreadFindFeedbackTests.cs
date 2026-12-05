using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadFindFeedbackTests
{
    [Theory]
    [InlineData(false, "word", true, true, 2, ThreadFindFeedbackKind.Empty)]
    [InlineData(true, "   ", false, false, 0, ThreadFindFeedbackKind.Empty)]
    [InlineData(true, "word", true, false, 0, ThreadFindFeedbackKind.Searching)]
    [InlineData(true, "word", false, true, 0, ThreadFindFeedbackKind.Failed)]
    [InlineData(true, "word", false, false, 0, ThreadFindFeedbackKind.NoResults)]
    [InlineData(true, "word", false, false, 2, ThreadFindFeedbackKind.Matches)]
    public void DistinguishesBlankLoadingFailureAndSettledResults(bool open, string query, bool pending, bool failed,
        int count, ThreadFindFeedbackKind expected)
    {
        Assert.Equal(expected, ThreadFindFeedback.Describe(open, query, pending, failed, count));
    }

    [Theory]
    [InlineData(false, " word ", true, "")]
    [InlineData(true, " word ", false, "")]
    [InlineData(true, " word ", true, "word")]
    public void OnlyCurrentMatchesSupplyHighlightText(bool open, string query, bool match, string expected) =>
        Assert.Equal(expected, ThreadFindFeedback.HighlightQuery(open, query, match));

    [Theory]
    [InlineData(0, 3, -1, 2)]
    [InlineData(2, 3, 1, 0)]
    [InlineData(0, 1, -1, 0)]
    [InlineData(1, 0, 1, 0)]
    [InlineData(0, 3, -8, 1)]
    public void NavigationWrapsWithoutChangingEmptyState(int index, int total, int delta, int expected) =>
        Assert.Equal(expected, ThreadFindFeedback.Step(index, total, delta));
}
