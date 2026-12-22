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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BracketedPasteWaitsBehindStartupWithoutRevivingARetiredAttachment(bool retire)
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
        var paste = session.TryWritePasteWithResultAsync(payload, bracketed: true, attachment.Token);
        Assert.False(paste.IsCompleted);
        Assert.Empty(sink.Frames);
        if (retire)
        {
            attachment.Cancel();
            Assert.Equal(TerminalUserInputResult.ClosedBeforeWrite,
                await paste.WaitAsync(TimeSpan.FromSeconds(3)));
        }
        awaitingMode.SetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await prior.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal([prefix], fixture.Written.ToArray());
        if (retire)
        {
            Assert.Empty(sink.Frames);
            return;
        }
        Assert.Equal(TerminalUserInputResult.Written, await paste.WaitAsync(TimeSpan.FromSeconds(3)));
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

    [Fact]
    public async Task ARejectedSecondPasteChunkNeverLeaksIntoAReplacementEndpoint()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var enteredSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted = new ConcurrentQueue<string>();
        using var oldSink = new PasteSink(duringWrite: async (bytes, token) =>
        {
            var frame = Encoding.UTF8.GetString(bytes.Span);
            attempted.Enqueue(frame);
            if (frame.Length != 0 && frame[0] == 'b')
            {
                enteredSecond.TrySetResult();
                await releaseSecond.Task.WaitAsync(token);
                throw new IOException("Inert endpoint rejects the held second paste chunk.");
            }
        });
        using var replacementSink = new PasteSink();
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var constructor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        InteractivePtySession Endpoint(PasteSink sink) =>
            (InteractivePtySession)constructor.Invoke(["same-display-id", plan, sink, Array.Empty<byte>(), new VtScreenBuffer(80, 24)]);
        using var original = Endpoint(oldSink);
        using var replacement = Endpoint(replacementSink);
        var first = new string('a', 65536);
        var second = new string('b', 65536);
        var third = new string('c', 8928);
        var paste = original.TryWritePasteWithResultAsync(first + second + third, bracketed: true, deadline.Token);
        try
        {
            await enteredSecond.Task.WaitAsync(deadline.Token);
            Assert.False(paste.IsCompleted);
            Assert.Equal(["\u001b[200~", first], oldSink.Frames.ToArray().Select(Encoding.UTF8.GetString).ToArray());
            Assert.Empty(replacementSink.Frames);
            await replacement.WriteBytesAsync("after"u8.ToArray(), deadline.Token).WaitAsync(deadline.Token);
        }
        finally { releaseSecond.TrySetResult(); }
        Assert.Equal(TerminalUserInputResult.DeliveryUncertain, await paste.WaitAsync(deadline.Token));
        Assert.Equal(["\u001b[200~", first, second, "\u001b[201~"], attempted.ToArray());
        Assert.Equal(["\u001b[200~", first, "\u001b[201~"], oldSink.Frames.ToArray().Select(Encoding.UTF8.GetString).ToArray());
        Assert.Equal(["after"], replacementSink.Frames.ToArray().Select(Encoding.UTF8.GetString).ToArray());
    }

    private sealed class PasteSink(Action<ReadOnlyMemory<byte>>? beforeWrite = null,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask>? duringWrite = null) : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<byte[]> Frames { get; } = new();
        public Stream Output => Stream.Null;
        public Task<int?> Completion => _exit.Task;
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            beforeWrite?.Invoke(data);
            if (duringWrite is not null) await duringWrite(data, cancellationToken);
            Frames.Enqueue(data.ToArray());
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
