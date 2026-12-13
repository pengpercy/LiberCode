using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClipboardWriteObserverTests
{
    [Fact]
    public async Task NotifyBeforeWritingAndRemoveSubscription()
    {
        // T3 copyTextWithHaptic.test.ts:63-78
        var writes = new ClipboardWriteObserver();
        var events = new List<string>();
        void CancelPending() => events.Add("cancel-pending");
        writes.Starting += CancelPending;
        try
        {
            var copied = await writes.TryCopyTextAsync("https://example.com/link", value =>
            {
                events.Add($"clipboard:{value}");
                return Task.CompletedTask;
            });
            Assert.True(copied);
            Assert.Equal(["cancel-pending", "clipboard:https://example.com/link"], events);
        }
        finally { writes.Starting -= CancelPending; }

        writes.NotifyStart();
        Assert.Equal(["cancel-pending", "clipboard:https://example.com/link"], events);
    }

    [Fact]
    public async Task AFailedNewWriteStillSupersedesOnlyItsOwnPendingRead()
    {
        var writes = new ClipboardWriteObserver();
        var other = new ClipboardWriteObserver();
        int cancelled = 0, unrelated = 0;
        writes.Starting += () => cancelled++;
        other.Starting += () => unrelated++;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = writes.TryCopyTextAsync("temporary", _ => completion.Task);
        Assert.Equal(1, cancelled);
        Assert.False(result.IsCompleted);
        completion.SetException(new UnauthorizedAccessException());
        Assert.False(await result);
        Assert.Equal(1, cancelled);
        Assert.Equal(0, unrelated);
    }
}
