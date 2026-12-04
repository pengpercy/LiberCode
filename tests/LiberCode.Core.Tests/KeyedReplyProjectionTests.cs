using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public class KeyedReplyProjectionTests
{
    [Fact]
    public void LateSnapshotRewritesOnlyItsFoldedMessageAndKeepsFinalReply()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.Apply("a", "First ", false, 0, "start A", out _));
        Assert.True(model.Apply("a", "draft", false, 0, "chunk A", out var progress));
        Assert.False(progress);
        Assert.Equal("First draft", model.FinalText);
        Assert.True(model.Apply("b", "Final", true, 3, "start B", out progress));
        Assert.True(progress);
        Assert.Equal("Final", model.FinalText);
        Assert.Equal("First draft", Assert.Single(model.Progress).Markdown);

        Assert.True(model.Apply("a", "First revision", true, 4, "later", out progress));
        Assert.True(progress);
        var first = Assert.Single(model.Progress);
        Assert.Equal("First revision", first.Markdown);
        Assert.Equal(0, first.AfterActivityCount);
        Assert.Equal("start A", first.Timestamp);
        Assert.Equal("Final", model.FinalText);
        Assert.Equal("start B", model.FinalTimestamp);
    }

    [Fact]
    public void ClearingLatestPromotesPriorAndDoesNotResurrectAnEmptyMessage()
    {
        var model = new KeyedReplyProjection();
        Assert.False(model.Apply("empty", "", true, 0, "empty", out _));
        Assert.True(model.Apply("a", "first", true, 1, "first", out _));
        Assert.True(model.Apply("b", "remove", true, 2, "second", out _));
        Assert.True(model.Apply("b", "", true, 3, "clear", out _));
        Assert.Equal("first", model.FinalText);
        Assert.Empty(model.Progress);
        Assert.True(model.Apply("empty", "historic", false, 4, "restore", out _));
        Assert.Equal("first", model.FinalText);
        Assert.Equal(0, Assert.Single(model.Progress).AfterActivityCount);
        Assert.False(model.Apply("a", "first", true, 4, "duplicate", out _));
    }

    [Fact]
    public void RefusesUnboundedInputBeforeReplacingExistingText()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.Apply("a", new string('x', 1_999_999), true, 0, "a", out _));
        Assert.False(model.Apply("b", "two", true, 1, "b", out _));
        Assert.False(model.Apply(new string('b', 513), "x", true, 1, "b", out _));
        Assert.Equal(1_999_999, model.FinalText.Length);
        Assert.True(model.Apply("a", "small", true, 2, "a", out _));
        Assert.Equal("small", model.FinalText);
    }
}
