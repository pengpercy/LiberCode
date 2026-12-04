using LiberCode.Core.Lifecycle;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BackgroundWorkGateTests
{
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
