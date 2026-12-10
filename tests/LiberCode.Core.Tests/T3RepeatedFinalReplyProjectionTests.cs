using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RepeatedFinalReplyProjectionTests
{
    [Fact]
    public void IdenticalProgressAndFinalTextStaySeparateWhileSameItemReplayDoesNotDuplicateEither()
    {
        const string reply = "A synthetic answer.";
        var projection = new KeyedReplyProjection();

        Assert.True(projection.Apply("progress", reply, replace: false, 0, "first", out _));
        Assert.True(projection.SealForUserInput());
        Assert.True(projection.Apply("final", reply, replace: false, 1, "second", out _));
        Assert.False(projection.Apply("final", reply, replace: true, 1, "replay", out _));

        Assert.Equal(reply, projection.FinalText);
        Assert.Equal("second", projection.FinalTimestamp);
        Assert.Equal(reply, Assert.Single(projection.Progress).Markdown);
    }
}
