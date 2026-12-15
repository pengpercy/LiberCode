using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitDetailsRefreshQueueTests
{
    [Fact]
    public async Task RefreshesQueuedBehindActiveShareFreshTrailingRead()
    {
        var queue = new GitDetailsRefreshQueue();
        var owner = new object();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observations = new List<bool>();
        var dirty = false;
        var reads = 0;

        async Task ReadAsync()
        {
            var snapshot = dirty;
            if (++reads == 1)
            {
                started.SetResult();
                await release.Task;
            }
            observations.Add(snapshot);
        }

        var first = queue.RequestAsync(owner, ReadAsync);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        dirty = true;
        var second = queue.RequestAsync(owner, () => throw new InvalidOperationException("Superseded trailing callback ran."));
        var third = queue.RequestAsync(owner, ReadAsync);
        Assert.Same(second, third);
        Assert.Equal(1, reads);
        release.SetResult();
        await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { false, true }, observations);
        await queue.RequestAsync(owner, ReadAsync);
        Assert.Equal(new[] { false, true, true }, observations);
    }

    [Fact]
    public async Task ChangedOwnerDropsQueuedReadWithoutWaitingForPreviousOwner()
    {
        var queue = new GitDetailsRefreshQueue();
        var oldOwner = new object();
        var newOwner = new object();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.RequestAsync(oldOwner, () => release.Task);
        var dropped = queue.RequestAsync(oldOwner, () => throw new InvalidOperationException("Stale queued read started."));

        var newCalls = 0;
        Task ReadNew()
        {
            newCalls++;
            return Task.CompletedTask;
        }
        await queue.RequestAsync(newOwner, ReadNew).WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dropped);
        release.SetResult();
        await active.WaitAsync(TimeSpan.FromSeconds(5));
        await queue.RequestAsync(newOwner, ReadNew);
        Assert.Equal(2, newCalls);
    }
}
