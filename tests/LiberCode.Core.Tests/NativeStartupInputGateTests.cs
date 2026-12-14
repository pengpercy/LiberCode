using System.Collections.Concurrent;
using System.Reflection;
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

    [Fact]
    public async Task BracketedPasteCannotOvertakeAnAlreadyHeldStartupWrite()
    {
        using var lifetime = new CancellationTokenSource();
        using var attachment = new CancellationTokenSource();
        var fixture = new InputFixture(lifetime.Token);
        using var sink = new PasteSink();
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var constructor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)constructor.Invoke(["pending-pty", plan, sink, Array.Empty<byte>(), new VtScreenBuffer(80, 24)]);
        typeof(InteractivePtySession).GetField("_startupInput", hidden)!.SetValue(session, fixture.Gate);
        var prefix = new string('x', 5000) + "\r";
        var prior = session.SubmitStartupInputAsync(Encoding.UTF8.GetBytes(prefix), out var mayDefer)!;
        Assert.True(mayDefer);
        var awaitingMode = await fixture.NextProbeAsync();
        Assert.False(prior.IsCompleted);
        var payload = new string('界', 24_000);
        var result = await session.TryWritePasteWithResultAsync(payload, bracketed: true, attachment.Token);
        Assert.Equal(TerminalUserInputResult.RejectedBeforeWrite, result);
        Assert.Empty(sink.Frames);
        awaitingMode.SetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await prior.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal([prefix], fixture.Written.ToArray());
        // Completion of the earlier input precedes exit of its queue worker.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!await fixture.Gate.CanStartOwnedChunkPasteAsync(timeout.Token))
            await Task.Delay(1, timeout.Token);
        Assert.Empty(sink.Frames);
        Assert.Equal(TerminalUserInputResult.Written,
            await session.TryWritePasteWithResultAsync(payload, bracketed: true, attachment.Token));
        var frames = sink.Frames.ToArray();
        Assert.Equal(4, frames.Length);
        Assert.Equal("\u001b[200~", Encoding.UTF8.GetString(frames[0]));
        Assert.All(frames[1..^1], frame => Assert.InRange(frame.Length, 1, 65536));
        Assert.Equal(payload, string.Concat(frames[1..^1].Select(Encoding.UTF8.GetString)));
        Assert.Equal("\u001b[201~", Encoding.UTF8.GetString(frames[^1]));
    }

    [Theory]
    [InlineData(false, TerminalUserInputResult.DeliveryUncertain)]
    [InlineData(true, TerminalUserInputResult.ClosedBeforeWrite)]
    public async Task AnOpenedPasteWithoutPayloadStillNeedsAnAcknowledgedCloser(
        bool acceptsCloser, TerminalUserInputResult expected)
    {
        using var attachment = new CancellationTokenSource();
        var writes = 0;
        using var sink = new PasteSink(bytes =>
        {
            if (++writes == 1) attachment.Cancel();
            else if (!acceptsCloser) throw new IOException("Inert terminal fixture rejects cleanup.");
        });
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var constructor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)constructor.Invoke(["owned-pty", plan, sink, Array.Empty<byte>(), new VtScreenBuffer(80, 24)]);
        var result = await session.TryWritePasteWithResultAsync("fixture", bracketed: true, attachment.Token);
        Assert.Equal(2, writes); // opener and one balancing attempt; no payload or automatic replay
        var acknowledged = acceptsCloser ? new[] { "\u001b[200~", "\u001b[201~" } : ["\u001b[200~"];
        Assert.Equal(acknowledged, sink.Frames.ToArray().Select(Encoding.UTF8.GetString).ToArray());
        Assert.Equal(expected, result);
    }

    private sealed class PasteSink(Action<ReadOnlyMemory<byte>>? beforeWrite = null) : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<byte[]> Frames { get; } = new();
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            beforeWrite?.Invoke(data);
            Frames.Enqueue(data.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) { }
        public void Dispose() => _exit.TrySetResult(null);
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
