using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalViewportTests
{
    [Theory]
    [InlineData(0, 80)]
    [InlineData(-1, 80)]
    [InlineData(24, 0)]
    [InlineData(24, -1)]
    [InlineData(TerminalGeometry.MaxRows + 1, 80)]
    [InlineData(24, TerminalGeometry.MaxColumns + 1)]
    [InlineData(int.MaxValue, int.MinValue)]
    public async Task InvalidDimensionsNeverReachTheBackend(int rows, int columns)
    {
        using var viewport = new TerminalViewport();
        var lease = viewport.Attach("fixture", (_, _) => throw new InvalidOperationException("resize should not run"));
        Assert.Equal(TerminalResizeOutcome.InvalidSize, await viewport.ResizeAsync(lease, rows, columns));
        Assert.False(TerminalGeometry.TryCreate(rows, columns, out _));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(24, 80)]
    [InlineData(TerminalGeometry.MaxRows, TerminalGeometry.MaxColumns)]
    public async Task ExactRowsAndColumnsArePassedToTheVerifiedBackend(int rows, int columns)
    {
        using var viewport = new TerminalViewport();
        var received = new List<TerminalGeometry>();
        var lease = viewport.Attach("fixture", (size, _) => { received.Add(size); return ValueTask.CompletedTask; });
        Assert.True(lease.SupportsResize);
        Assert.Equal(TerminalResizeOutcome.Applied, await viewport.ResizeAsync(lease, rows, columns));
        var observed = Assert.Single(received);
        Assert.Equal(rows, observed.Rows);
        Assert.Equal(columns, observed.Columns);
    }

    [Theory]
    [InlineData("redirected standard streams")]
    [InlineData("Linux script wrapper without resize adapter")]
    public async Task UnsupportedBackendsDoNotPretendToResize(string displayId)
    {
        using var viewport = new TerminalViewport();
        var lease = viewport.Attach(displayId);
        Assert.False(lease.SupportsResize);
        Assert.Equal(TerminalResizeOutcome.Unsupported, await viewport.ResizeAsync(lease, 24, 80));
        Assert.True(viewport.Detach(lease));
        Assert.Equal(TerminalResizeOutcome.StaleSession, await viewport.ResizeAsync(lease, 25, 81));
        Assert.False(viewport.Detach(lease));
    }

    [Fact]
    public async Task ReplacementWithTheSameVisibleIdNeverReceivesOldQueuedGeometry()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewport = new TerminalViewport();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var oldCalls = new List<TerminalGeometry>();
        var newCalls = new List<TerminalGeometry>();
        var old = viewport.Attach("same tab ID", async (size, ct) =>
        {
            oldCalls.Add(size);
            using var registration = ct.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            // Simulate a backend replying late even after a cancellation request.
            await finishOld.Task.WaitAsync(deadline.Token);
        });
        var running = viewport.ResizeAsync(old, 10, 20, deadline.Token).AsTask();
        try
        {
            await entered.Task.WaitAsync(deadline.Token);
            var queued = viewport.ResizeAsync(old, 30, 40, deadline.Token).AsTask();
            var replacement = viewport.Attach(old.TerminalId, (size, _) =>
            {
                newCalls.Add(size);
                return ValueTask.CompletedTask;
            });
            Assert.NotSame(old, replacement);
            await cancelled.Task.WaitAsync(deadline.Token);
            Assert.Equal(TerminalResizeOutcome.StaleSession, await queued.WaitAsync(deadline.Token));
            Assert.False(viewport.Detach(old));
            Assert.Equal(TerminalResizeOutcome.StaleSession, await viewport.ResizeAsync(old, 50, 60, deadline.Token));
            Assert.Equal(TerminalResizeOutcome.Applied, await viewport.ResizeAsync(replacement, 70, 80, deadline.Token));
            Assert.Equal(70, Assert.Single(newCalls).Rows);
            finishOld.TrySetResult();
            Assert.Equal(TerminalResizeOutcome.StaleSession, await running.WaitAsync(deadline.Token));
            Assert.Equal(10, Assert.Single(oldCalls).Rows);
        }
        finally { finishOld.TrySetResult(); }
    }

    [Fact]
    public async Task AViewportBurstOnlyDeliversTheLatestWaitingGeometry()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewport = new TerminalViewport();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var calls = new List<TerminalGeometry>();
        var lease = viewport.Attach("fixture", async (size, ct) =>
        {
            calls.Add(size);
            if (calls.Count != 1) return;
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
        });
        var first = viewport.ResizeAsync(lease, 20, 70, deadline.Token).AsTask();
        try
        {
            await entered.Task.WaitAsync(deadline.Token);
            var middle = viewport.ResizeAsync(lease, 21, 71, deadline.Token).AsTask();
            var latest = viewport.ResizeAsync(lease, 22, 72, deadline.Token).AsTask();
            release.TrySetResult();
            Assert.Equal(TerminalResizeOutcome.Superseded, await first.WaitAsync(deadline.Token));
            Assert.Equal(TerminalResizeOutcome.Superseded, await middle.WaitAsync(deadline.Token));
            Assert.Equal(TerminalResizeOutcome.Applied, await latest.WaitAsync(deadline.Token));
            Assert.Equal(new[] { 20, 22 }, calls.Select(size => size.Rows));
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ClosingCancelsInFlightAndRejectsForeignOrClosedLeases()
    {
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var viewport = new TerminalViewport();
        using var foreign = new TerminalViewport();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var other = foreign.Attach("same tab ID");
        var lease = viewport.Attach(other.TerminalId, async (_, ct) =>
        {
            running.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        });
        Assert.Equal(TerminalResizeOutcome.StaleSession, await viewport.ResizeAsync(other, 24, 80, deadline.Token));

        var pending = viewport.ResizeAsync(lease, 24, 80, deadline.Token).AsTask();
        await running.Task.WaitAsync(deadline.Token);
        viewport.Dispose();
        Assert.Equal(TerminalResizeOutcome.StaleSession, await pending.WaitAsync(deadline.Token));
        Assert.Equal(TerminalResizeOutcome.StaleSession, await viewport.ResizeAsync(lease, 25, 81, deadline.Token));
        Assert.False(viewport.Detach(lease));
        Assert.Throws<ObjectDisposedException>(() => viewport.Attach("closed"));
    }

    [Fact]
    public async Task BackendFailureIsNotTreatedAsSuccessAndCanBeRecheckedByCaller()
    {
        using var viewport = new TerminalViewport();
        var calls = 0;
        var lease = viewport.Attach("fixture", (_, _) =>
        {
            if (++calls == 1) throw new IOException("inert synthetic failure");
            return ValueTask.CompletedTask;
        });
        Assert.Equal(TerminalResizeOutcome.BackendFailed, await viewport.ResizeAsync(lease, 24, 80));
        Assert.Equal(1, calls);
        Assert.Equal(TerminalResizeOutcome.Applied, await viewport.ResizeAsync(lease, 25, 81));
        Assert.Equal(2, calls);
    }
}
