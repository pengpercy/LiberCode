using LiberCode.Core.Lifecycle;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BackgroundWorkGateTests
{
    [Fact]
    public async Task IdenticalRefreshIsSkippedWhileFakeProbeRunsAndCanRunAgainAfterCompletion()
    {
        var lifetime = new BackgroundWorkGate();
        var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = (Interactive: false, UpdateChecks: true, ConfigurationRevision: 1L);
        var calls = 0;
        async Task FakeRefresh()
        {
            using var request = lifetime.TryBeginDistinct(key);
            if (request is null) return;
            calls++;
            await releaseProbe.Task.WaitAsync(request.Cancellation.Token);
        }

        var first = FakeRefresh();
        await FakeRefresh();
        Assert.Equal(1, calls);
        releaseProbe.SetResult();
        await first;
        await FakeRefresh();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void SupersededRequestCannotRemoveItsReplacementAndCloseRejectsAllKeys()
    {
        var lifetime = new BackgroundWorkGate();
        using var first = lifetime.TryBeginDistinct((true, 1))!;
        using var configurationEdit = lifetime.TryBeginDistinct((true, 2))!;
        first.Cancellation.Cancel();

        // Returning to the same inputs should not wait for a cancelled worker's cleanup.
        using var replacement = lifetime.TryBeginDistinct((true, 1))!;
        Assert.NotNull(replacement);
        first.Dispose();
        Assert.Null(lifetime.TryBeginDistinct((true, 1)));

        Assert.True(lifetime.Close());
        Assert.True(replacement.Cancellation.IsCancellationRequested);
        Assert.True(configurationEdit.Cancellation.IsCancellationRequested);
        Assert.Null(lifetime.TryBeginDistinct((true, 3)));
    }

    [Fact]
    public void ClosingRejectsQueuedRegistrationBeforeCallingItsWorker()
    {
        var lifetime = new BackgroundWorkGate();
        using var admitted = lifetime.TryBegin();
        Assert.NotNull(admitted);

        var calls = 0;
        void QueuedRefresh()
        {
            using var ticket = lifetime.TryBegin();
            if (ticket is not null) calls++;
        }

        QueuedRefresh();
        Assert.True(lifetime.Close());
        QueuedRefresh();
        Assert.Equal(1, calls);
        Assert.True(admitted.IsCancellationRequested);
        Assert.True(lifetime.Token.IsCancellationRequested);
        Assert.False(lifetime.Close());
    }

    [Fact]
    public async Task AdmissionIsAlreadyClosedWhileAdmittedWorkCancels()
    {
        var lifetime = new BackgroundWorkGate();
        using var admitted = lifetime.TryBegin()!;
        var inCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = admitted.Token.Register(() =>
        {
            inCallback.TrySetResult();
            unblock.Task.GetAwaiter().GetResult();
        });

        var shutdown = Task.Run(lifetime.Close);
        try
        {
            await inCallback.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var rejected = lifetime.TryBegin();
            Assert.Null(rejected);
        }
        finally
        {
            unblock.TrySetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}
