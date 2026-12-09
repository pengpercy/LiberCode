using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalUiPublicationTests
{
    [Fact]
    public void AppendsCoalesceIntoOnePendingSnapshotAndTheNextBatchCanStillBeClaimed()
    {
        var buffer = new TerminalOutputBuffer();
        Assert.False(buffer.TryReadPendingPublication(out _));
        Assert.True(buffer.Append("first"));
        Assert.True(buffer.TryReadPendingPublication(out var first));
        Assert.Equal("first", first);
        Assert.True(buffer.Append("a"));
        Assert.False(buffer.Append("b"));
        Assert.False(buffer.Append("c"));
        Assert.True(buffer.TryReadPendingPublication(out var more));
        Assert.Equal("first\na\nb\nc", more);
        Assert.Equal("first", first);
        Assert.False(buffer.TryReadPendingPublication(out _));
    }

    [Fact]
    public void ClosingOneBufferRetiresOnlyItsPendingOutput()
    {
        var closing = new TerminalOutputBuffer();
        var unaffected = new TerminalOutputBuffer();
        Assert.True(closing.Append("stale"));
        Assert.True(unaffected.Append("quiet"));
        closing.Close();
        closing.Close();
        Assert.False(closing.TryReadPendingPublication(out var closed));
        Assert.Empty(closed);
        Assert.False(closing.Append("late"));
        Assert.Empty(closing.ReadForPublication());
        Assert.True(unaffected.TryReadPendingPublication(out var stillPending));
        Assert.Equal("quiet", stillPending);
    }
}
