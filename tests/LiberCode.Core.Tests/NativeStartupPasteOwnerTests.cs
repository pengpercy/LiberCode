using System.Collections.Concurrent;
using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeStartupPasteOwnerTests
{
    [Fact]
    public async Task RetiredHeldPasteDoesNotDiscardOtherOrUnownedInput()
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var retired = new CancellationTokenSource();
        using var active = new CancellationTokenSource();
        var fixture = new Fixture(lifetime.Token);
        var old = fixture.Submit("old", retired.Token);
        var other = fixture.Submit("active", active.Token);
        var unowned = fixture.Submit("ordinary");
        await fixture.Probing.Task.WaitAsync(lifetime.Token);
        Assert.Empty(fixture.Written);

        retired.Cancel();
        var fresh = fixture.Submit("fresh", active.Token);
        Assert.Equal(TerminalUserInputResult.ClosedBeforeWrite, await old.WaitAsync(lifetime.Token));
        Assert.Equal(TerminalUserInputResult.Written,
            await fixture.Gate.SubmitAsync("N"u8.ToArray(), overlong: false).WaitAsync(lifetime.Token));
        Assert.Equal(["N"], fixture.Written.ToArray());

        fixture.Raw.TrySetResult(NativePtyInputMode.Noncanonical);
        var results = await Task.WhenAll(other, unowned, fresh).WaitAsync(lifetime.Token);
        Assert.All(results, result => Assert.Equal(TerminalUserInputResult.Written, result));
        Assert.Equal(["N", "active", "ordinary", "fresh"], fixture.Written.ToArray());
    }

    [Theory]
    [InlineData(24, 5_000)]
    [InlineData(1, 1024 * 1024)]
    public async Task RetiredHeldEntriesReturnCountAndByteCapacityWithoutWaitingForRaw(int count, int bytes)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var retired = new CancellationTokenSource();
        using var active = new CancellationTokenSource();
        var fixture = new Fixture(lifetime.Token);
        var body = new byte[bytes];
        Array.Fill(body, (byte)'p');
        var held = Enumerable.Range(0, count)
            .Select(_ => fixture.Gate.SubmitAsync(body, overlong: true, retired.Token)).ToArray();
        await fixture.Probing.Task.WaitAsync(lifetime.Token);
        Assert.All(held, pending => Assert.False(pending.IsCompleted));
        Assert.Equal(TerminalUserInputResult.RejectedBeforeWrite,
            await fixture.Submit("before", active.Token).WaitAsync(lifetime.Token));
        retired.Cancel();
        var after = fixture.Submit("after", active.Token);
        Assert.All(await Task.WhenAll(held).WaitAsync(lifetime.Token),
            result => Assert.Equal(TerminalUserInputResult.ClosedBeforeWrite, result));
        Assert.False(after.IsCompleted);
        Assert.Empty(fixture.Written);

        fixture.Raw.TrySetResult(NativePtyInputMode.Noncanonical);
        Assert.Equal(TerminalUserInputResult.Written, await after.WaitAsync(lifetime.Token));
        Assert.Equal(["after"], fixture.Written.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevocationBeforeWriterAdmissionAppliesToDequeuedAndAlreadyRawInput(bool establishRaw)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var retired = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new ConcurrentQueue<string>();
        var gate = new NativeStartupInputGate(
            _ => ValueTask.FromResult(NativePtyInputMode.Noncanonical),
            async (bytes, current, token) =>
            {
                var text = Encoding.UTF8.GetString(bytes);
                if (text == "retired")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                    Assert.NotNull(current);
                }
                if (token.IsCancellationRequested || current is not null && !current())
                    return TerminalUserInputResult.ClosedBeforeWrite;
                written.Enqueue(text);
                return TerminalUserInputResult.Written;
            }, lifetime.Token);
        if (establishRaw)
            Assert.True(await gate.CanStartOwnedChunkPasteAsync(lifetime.Token));

        var pending = gate.SubmitAsync("retired"u8.ToArray(), overlong: true, retired.Token);
        await entered.Task.WaitAsync(lifetime.Token);
        retired.Cancel();
        release.TrySetResult();
        Assert.Equal(TerminalUserInputResult.ClosedBeforeWrite, await pending.WaitAsync(lifetime.Token));
        Assert.Empty(written);

        Assert.Equal(TerminalUserInputResult.Written,
            await gate.SubmitAsync("current"u8.ToArray(), overlong: true, lifetime.Token).WaitAsync(lifetime.Token));
        Assert.Equal(["current"], written.ToArray());
    }

    private sealed class Fixture(CancellationToken lifetime)
    {
        public TaskCompletionSource Probing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<NativePtyInputMode> Raw { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> Written { get; } = new();
        private NativeStartupInputGate? _gate;
        public NativeStartupInputGate Gate => _gate ??= new(
            async token =>
            {
                Probing.TrySetResult();
                return await Raw.Task.WaitAsync(token);
            },
            (bytes, current, token) =>
            {
                if (token.IsCancellationRequested || current is not null && !current())
                    return ValueTask.FromResult(TerminalUserInputResult.ClosedBeforeWrite);
                Written.Enqueue(Encoding.UTF8.GetString(bytes));
                return ValueTask.FromResult(TerminalUserInputResult.Written);
            },
            lifetime);
        // The tested gate already received an explicit overlong classification.
        // Small labels keep assertions legible; the capacity test uses real sizes.
        public Task<TerminalUserInputResult> Submit(string text, CancellationToken owner = default) =>
            Gate.SubmitAsync(Encoding.UTF8.GetBytes(text), overlong: true, owner);
    }
}
