using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeStartupInputGateTests
{
    [Fact]
    public async Task TwoCanonicalLongLinesWaitForExactRawWhileShortInputPassesFirst()
    {
        using var lifetime = new CancellationTokenSource();
        var fixture = new InputFixture(lifetime.Token);
        var first = fixture.Send(new string('x', 5000) + "\r");
        var second = fixture.Send(new string('z', 5000) + "\r");
        (await fixture.NextProbeAsync()).SetResult(NativePtyInputMode.Canonical);
        var next = await fixture.NextProbeAsync();
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        Assert.Equal(TerminalUserInputResult.Written, await fixture.Send("y\r"));
        Assert.Equal(["y\r"], fixture.Written.ToArray());
        next.SetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await first.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(TerminalUserInputResult.Written, await second.WaitAsync(TimeSpan.FromSeconds(3)));

        // Startup readiness is permanent; a later canonical program doesn't re-arm the gate.
        Assert.Equal(TerminalUserInputResult.Written, await fixture.Send(new string('x', 5000) + "\r"));
        Assert.Equal(["y\r", new string('x', 5000) + "\r", new string('z', 5000) + "\r", new string('x', 5000) + "\r"],
            fixture.Written.ToArray());
        Assert.False(fixture.Probes.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosingOrReachingDeadlineNeverWritesHeldBytes(bool close)
    {
        using var lifetime = new CancellationTokenSource();
        var clock = new AdjustableClock();
        var fixture = new InputFixture(lifetime.Token, clock);
        var first = fixture.Send(new string('x', 5000) + "\r");
        var second = fixture.Send(new string('z', 5000) + "\r");
        var awaiting = await fixture.NextProbeAsync();
        Assert.Equal(TerminalUserInputResult.Written, await fixture.Send("y\r"));
        if (close) lifetime.Cancel();
        else
        {
            clock.Timestamp = 61;
            awaiting.SetResult(NativePtyInputMode.Canonical);
        }

        var expected = close ? TerminalUserInputResult.ClosedBeforeWrite : TerminalUserInputResult.RejectedBeforeWrite;
        Assert.Equal(expected, await first.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(expected, await second.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(["y\r"], fixture.Written.ToArray());
        Assert.False(fixture.Probes.Reader.TryRead(out _));
    }

    [Fact]
    public async Task CancelPendingDoesNotSendHeldBytesOnLateRawReply()
    {
        using var lifetime = new CancellationTokenSource();
        var fixture = new InputFixture(lifetime.Token);
        var longLine = fixture.Send(new string('x', 5000) + "\r");
        var awaiting = await fixture.NextProbeAsync();
        fixture.Gate.DiscardPending();
        Assert.Equal(TerminalUserInputResult.ClosedBeforeWrite, await longLine.WaitAsync(TimeSpan.FromSeconds(3)));
        awaiting.SetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await fixture.Send("y\r"));
        Assert.Equal(["y\r"], fixture.Written.ToArray());
    }

    [Fact]
    public async Task ARevokedPasteCannotPublishReadinessFromALateRawReply()
    {
        using var lifetime = new CancellationTokenSource();
        using var owner = new CancellationTokenSource();
        var fixture = new InputFixture(lifetime.Token);
        var retired = fixture.Gate.CanStartOwnedChunkPasteAsync(owner.Token).AsTask();
        var staleReply = await fixture.NextProbeAsync();
        owner.Cancel();
        fixture.Gate.DiscardPending();
        staleReply.TrySetResult(NativePtyInputMode.Noncanonical);
        Assert.False(await retired.WaitAsync(TimeSpan.FromSeconds(3)));

        var fresh = fixture.Gate.CanStartOwnedChunkPasteAsync(CancellationToken.None).AsTask();
        (await fixture.NextProbeAsync()).SetResult(NativePtyInputMode.Noncanonical);
        Assert.True(await fresh.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(await fixture.Gate.CanStartOwnedChunkPasteAsync(CancellationToken.None));
        Assert.False(fixture.Probes.Reader.TryRead(out _));
        Assert.Empty(fixture.Written);
    }

    [Fact]
    public async Task OwnedPasteCannotJumpAheadOfAnIndependentlyHeldStartupWrite()
    {
        using var lifetime = new CancellationTokenSource();
        var fixture = new InputFixture(lifetime.Token);
        var readiness = fixture.Gate.CanStartOwnedChunkPasteAsync(CancellationToken.None).AsTask();
        var readyProbe = await fixture.NextProbeAsync();
        var firstLine = new string('x', 5000) + "\r";
        var held = fixture.Send(firstLine);
        var startupProbe = await fixture.NextProbeAsync();
        readyProbe.SetResult(NativePtyInputMode.Noncanonical);
        Assert.False(await readiness.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(await fixture.Gate.CanStartOwnedChunkPasteAsync(CancellationToken.None));
        Assert.False(fixture.Probes.Reader.TryRead(out _));
        startupProbe.SetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await held.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal([firstLine], fixture.Written.ToArray());
    }

    [Fact]
    public void CanonicalThresholdIsPerLineAndMeasuredInUtf8Bytes()
    {
        var line = new string('x', 4095);
        Assert.False(NativeStartupInputGate.IsOverlongLine(Encoding.UTF8.GetBytes(line + "\r\n" + line)));
        Assert.True(NativeStartupInputGate.IsOverlongLine(Encoding.UTF8.GetBytes(new string('汉', 1366) + "\r")));
        Assert.True(NativeStartupInputGate.IsOverlongLine(Encoding.UTF8.GetBytes(line + "x")));
    }

    private sealed class InputFixture
    {
        internal Channel<TaskCompletionSource<NativePtyInputMode>> Probes { get; } =
            Channel.CreateUnbounded<TaskCompletionSource<NativePtyInputMode>>();
        internal ConcurrentQueue<string> Written { get; } = new();
        internal NativeStartupInputGate Gate { get; }

        internal InputFixture(CancellationToken lifetime, TimeProvider? clock = null)
        {
            Gate = new NativeStartupInputGate(async token =>
            {
                var result = new TaskCompletionSource<NativePtyInputMode>(TaskCreationOptions.RunContinuationsAsynchronously);
                Probes.Writer.TryWrite(result);
                return await result.Task.WaitAsync(token);
            }, (data, allowed, token) =>
            {
                if (token.IsCancellationRequested || allowed is not null && !allowed())
                    return ValueTask.FromResult(TerminalUserInputResult.ClosedBeforeWrite);
                Written.Enqueue(Encoding.UTF8.GetString(data));
                return ValueTask.FromResult(TerminalUserInputResult.Written);
            }, lifetime, clock);
        }

        internal async Task<TaskCompletionSource<NativePtyInputMode>> NextProbeAsync()
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            return await Probes.Reader.ReadAsync(deadline.Token);
        }

        internal Task<TerminalUserInputResult> Send(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return Gate.SubmitAsync(bytes, NativeStartupInputGate.IsOverlongLine(bytes));
        }
    }

    private sealed class AdjustableClock : TimeProvider
    {
        internal long Timestamp;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Volatile.Read(ref Timestamp);
    }
}
