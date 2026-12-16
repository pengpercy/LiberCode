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
    public void AnonymousProgressAndKeyedAnswersShareChronologyWithoutCollidingIds()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.AppendUnkeyed("getting started", false, 1, "legacy-start", out var progressChanged));
        Assert.False(progressChanged);
        Assert.True(model.SealUnkeyedMessage());
        Assert.Empty(model.FinalText);
        Assert.False(model.SealUnkeyedMessage());

        Assert.True(model.Apply("legacy:1", "tool result", true, 3, "keyed-start", out _));
        Assert.True(model.AppendUnkeyed("actual final", false, 7, "final-start", out _));
        Assert.True(model.Apply("legacy:1", "amended tool result", true, 8, "later", out _));
        Assert.True(model.AppendUnkeyed(" text", false, 8, "chunk", out _));

        Assert.Equal("actual final text", model.FinalText);
        Assert.Equal("final-start", model.FinalTimestamp);
        Assert.Collection(model.Progress,
            note =>
            {
                Assert.Equal(1, note.AfterActivityCount);
                Assert.Equal("getting started", note.Markdown);
            },
            note =>
            {
                Assert.Equal(3, note.AfterActivityCount);
                Assert.Equal("amended tool result", note.Markdown);
                Assert.Equal("keyed-start", note.Timestamp);
            });
    }

    [Fact]
    public void ClearingNewKeyedAnswerDoesNotPromoteTextSealedBeforeTool()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.AppendUnkeyed("prior", false, 0, "before tool", out _));
        Assert.True(model.SealUnkeyedMessage());
        Assert.True(model.Apply("new", "draft", true, 1, "after tool", out _));
        Assert.True(model.Apply("new", "", true, 2, "clear", out _));
        Assert.Empty(model.FinalText);
        Assert.Equal("prior", Assert.Single(model.Progress).Markdown);
        Assert.True(model.Apply("new", "re-amended", true, 3, "amend", out _));
        Assert.Equal("re-amended", model.FinalText);
        Assert.Equal("after tool", model.FinalTimestamp);
    }

    [Fact]
    public void ExplicitAnonymousMessageBoundaryKeepsEarlierMessageInProgress()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.AppendUnkeyed("first", false, 0, "first", out _));
        Assert.True(model.AppendUnkeyed("second", true, 0, "second", out var changed));
        Assert.True(changed);
        Assert.Equal("first", Assert.Single(model.Progress).Markdown);
        Assert.Equal("second", model.FinalText);
    }

    [Fact]
    public void EqualVisibleRepliesHaveDistinctOrdinalsAndSteerKeepsTheOriginalOrdinal()
    {
        var model = new KeyedReplyProjection();
        Assert.True(model.Apply("reply-a", "same", true, 0, "timestamp", out _));
        Assert.True(model.Apply("reply-b", "same", true, 0, "timestamp", out var changed));
        Assert.True(changed);
        Assert.True(model.Apply("reply-c", "same", true, 0, "timestamp", out changed));
        Assert.True(changed);

        // The rows are identical on all visible fields, so text, time and tool position
        // cannot be used as an identity for a reply that already appeared.
        Assert.Equal(2, model.Progress.Count);
        Assert.Equal(model.Progress[0], model.Progress[1]);
        Assert.Equal("same", model.FinalText);
        Assert.Equal(new[] { 0, 1 }, Ordinals());
        Assert.Equal(2, Assert.IsType<int>(ReadOrdinalProperty("FinalOrdinal")));
        Assert.Equal(3, Assert.IsType<int>(ReadOrdinalProperty("StartedCount")));

        Assert.True(model.SealForUserInput());
        Assert.Equal("", model.FinalText);
        Assert.Null(ReadOrdinalProperty("FinalOrdinal"));
        Assert.Equal(new[] { 0, 1, 2 }, Ordinals());
        Assert.Equal(3, Assert.IsType<int>(ReadOrdinalProperty("StartedCount")));

        Assert.True(model.Apply("reply-d", "same", true, 0, "timestamp", out changed));
        Assert.False(changed);
        Assert.Equal(new[] { 0, 1, 2 }, Ordinals());
        Assert.Equal(3, Assert.IsType<int>(ReadOrdinalProperty("FinalOrdinal")));
        Assert.Equal(4, Assert.IsType<int>(ReadOrdinalProperty("StartedCount")));

        Assert.True(model.Apply("reply-b", "revised", true, 0, "later", out changed));
        Assert.True(changed);
        Assert.Equal("revised", model.Progress[1].Markdown);
        Assert.Equal(new[] { 0, 1, 2 }, Ordinals());
        Assert.Equal(3, Assert.IsType<int>(ReadOrdinalProperty("FinalOrdinal")));
        Assert.Equal(4, Assert.IsType<int>(ReadOrdinalProperty("StartedCount")));

        IReadOnlyList<int> Ordinals() =>
            Assert.IsAssignableFrom<IReadOnlyList<int>>(ReadOrdinalProperty("ProgressOrdinals"));

        object? ReadOrdinalProperty(string name)
        {
            // Keep the exact same test runnable on the prior product for old-red evidence.
            var property = typeof(KeyedReplyProjection).GetProperty(name);
            Assert.True(property is not null, $"reply projection must expose {name}");
            return property!.GetValue(model);
        }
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
