using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AssistantSelectionRangeTests
{
    [Fact]
    public void NormalizesReverseSelectionsWithoutChangingTheirOffsets()
    {
        Assert.Equal(new TranscriptSelectionRange(0, 6, 1, 0), TranscriptSelectionRange.Normalize(2, 1, 0, 0, 6));
        Assert.Equal(new TranscriptSelectionRange(0, 1, 0, 5), TranscriptSelectionRange.Normalize(2, 0, 5, 0, 1));
    }

    [Theory]
    [InlineData(2, -1, 0, 1, 1)]
    [InlineData(2, 0, 0, 2, 1)]
    [InlineData(2, 0, -1, 1, 1)]
    [InlineData(0, 0, 0, 0, 0)]
    public void RejectsDetachedOutOfScopeOrNegativeEndpoints(int count, int anchor, int start, int extent, int end) =>
        Assert.Null(TranscriptSelectionRange.Normalize(count, anchor, start, extent, end));
}
