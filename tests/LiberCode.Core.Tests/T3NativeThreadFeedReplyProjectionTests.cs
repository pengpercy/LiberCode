using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeThreadFeedReplyProjectionTests
{
    [Fact]
    public void WithdrawingAnOlderReplyLeavesOneCompletedReplacementAndNoGhostProgress()
    {
        var projection = new KeyedReplyProjection();
        const string draftTime = "2026-06-20T00:00:02+00:00";
        const string finalTime = "2026-06-20T00:00:03+00:00";
        Assert.True(projection.Apply("draft", "Speculative reply", false, 0, draftTime, out _));
        Assert.True(projection.Apply("final", "Done", false, 1, finalTime, out _));
        Assert.Equal("Speculative reply", Assert.Single(projection.Progress).Markdown);

        Assert.True(projection.Apply("draft", "", true, 4, finalTime, out var changed));
        Assert.True(changed);
        Assert.Empty(projection.Progress);
        Assert.Equal("Done", projection.FinalText);
        Assert.Equal(finalTime, projection.FinalTimestamp);

        Assert.False(projection.Apply("draft", "", true, 4, finalTime, out changed));
        Assert.False(changed);
        Assert.Empty(projection.Progress);
        Assert.Equal("Done", projection.FinalText);
    }
}
