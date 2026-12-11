using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalInputAttachmentTests
{
    [Fact]
    public async Task InvalidatingAnAttachmentDisposesTheOldSourceWhileItsTokenCanFinishQueuedWaits()
    {
        var attachment = new TerminalInputAttachment();
        var detached = Assert.IsType<CancellationTokenSource>(attachment.Capture());
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = attachment.Enqueue((_, cancellation) => held.Task.WaitAsync(cancellation));
        var ran = false;
        var queued = attachment.Enqueue((_, _) => { ran = true; return Task.CompletedTask; });
        attachment.Invalidate();
        await Task.WhenAll(active, queued).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(ran);
        Assert.Throws<ObjectDisposedException>(() => _ = detached.Token);
    }

    [Fact]
    public void OrdinaryInputIsSynchronousAndDoesNotAllocateQueueWork()
    {
        var attachment = new TerminalInputAttachment();
        var target = new Counter();
        Action<Counter, int> send = static (item, value) => item.Count += value;
        Action<Exception> error = static failure => throw new InvalidOperationException("Unexpected send failure", failure);
        for (int i = 0; i < 128; i++) attachment.Send(target, 1, send, error);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++) attachment.Send(target, 1, send, error);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 256);
        Assert.Equal(1152, target.Count);
    }

    [Fact]
    public async Task FailingTypedInputReportsTheErrorAndDoesNotBreakPendingOrdering()
    {
        var attachment = new TerminalInputAttachment();
        var sendError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var target = new Counter();
        var head = attachment.Enqueue((_, token) => held.Task.WaitAsync(token));
        attachment.Send(target, 1, static (_, _) => throw new IOException("fixture"), error => sendError.SetResult(error));
        attachment.Send(target, 3, (counter, value) => { counter.Count += value; entered.SetResult(); },
            static _ => { });
        Assert.Equal(0, target.Count);
        held.SetResult();
        await Task.WhenAll(head, entered.Task).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3, target.Count);
        Assert.IsType<IOException>(await sendError.Task);
    }

    private sealed class Counter { public int Count; }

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
