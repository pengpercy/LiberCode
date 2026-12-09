using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalInputAttachmentTests
{
    [Fact]
    public void ADeferredValueOnlyBelongsToTheOriginalAttachment()
    {
        var attachment = new TerminalInputAttachment();
        var otherCanvas = new TerminalInputAttachment();
        var oldest = attachment.Capture();
        Assert.True(attachment.IsCurrent(oldest));
        Assert.False(otherCanvas.IsCurrent(oldest));

        attachment.Invalidate();
        var current = attachment.Capture();
        Assert.False(attachment.IsCurrent(oldest));
        Assert.True(attachment.IsCurrent(current));

        // A view can detach and remount the same tab instance. Its old
        // asynchronous inputs must still be invalid, even after remount.
        attachment.Invalidate();
        attachment.Invalidate();
        Assert.False(attachment.IsCurrent(oldest));
        Assert.False(attachment.IsCurrent(current));
        Assert.True(attachment.IsCurrent(attachment.Capture()));
    }
}
