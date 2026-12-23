namespace LiberCode.Core.Terminal;

public enum TerminalUserInputResult { Written, ClosedBeforeWrite, RejectedBeforeWrite, DeliveryUncertain }

/// <summary>Bounds only overlong authored terminal data before the real PTY first enters raw mode.</summary>
internal sealed class NativeStartupInputGate(
    Func<CancellationToken, ValueTask<NativePtyInputMode>> probe,
    Func<byte[], Func<bool>?, CancellationToken, ValueTask<TerminalUserInputResult>> write,
    CancellationToken lifetime,
    TimeProvider? clock = null,
    TimeSpan? holdLimit = null)
{
    internal const int CanonicalLineLimit = 4095;
    private const int MaxHeldBytes = 1024 * 1024;
    private const int MaxHeldInputs = 24;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeSpan _limit = holdLimit ?? TimeSpan.FromSeconds(60);
    private readonly object _gate = new();
    private readonly Queue<Held> _held = new();
    private int _generation;
    private int _heldBytes;
    private bool _worker;
    private TaskCompletionSource? _startupDrain;
    private bool _sawRaw;
    private bool _initialWatchStarted;

    private sealed record Held(byte[] Bytes, int Generation, long Since, CancellationToken Attachment,
        TaskCompletionSource<TerminalUserInputResult> Completion);

    internal static bool IsOverlongLine(ReadOnlySpan<byte> input)
    {
        if (input.Length <= CanonicalLineLimit) return false;
        var line = 0;
        foreach (var value in input)
        {
            if (value is 10 or 13) line = 0;
            else if (++line > CanonicalLineLimit) return true;
        }
        return false;
    }

    internal Task<TerminalUserInputResult> SubmitAsync(byte[] authored, bool overlong,
        CancellationToken attachment = default)
    {
        if (lifetime.IsCancellationRequested || attachment.IsCancellationRequested)
            return Task.FromResult(TerminalUserInputResult.ClosedBeforeWrite);
        if (!overlong)
        {
            if (Volatile.Read(ref _sawRaw)) return write(authored, null, lifetime).AsTask();
            lock (_gate)
            {
                if (!_sawRaw && !_worker && !_initialWatchStarted)
                {
                    _initialWatchStarted = true;
                    _ = Task.Run(ObserveShortAsync);
                }
            }
            return write(authored, null, lifetime).AsTask();
        }

        lock (_gate)
        {
            if (attachment.IsCancellationRequested || lifetime.IsCancellationRequested)
                return Task.FromResult(TerminalUserInputResult.ClosedBeforeWrite);
            PruneRetiredAttachments();
            if (_sawRaw && !_worker)
            {
                var generation = _generation;
                return write(authored, attachment.CanBeCanceled
                    ? () => OwnsStartupInput(generation, attachment) : null, lifetime).AsTask();
            }
            if (_held.Count >= MaxHeldInputs || authored.Length > MaxHeldBytes - _heldBytes)
                return Task.FromResult(TerminalUserInputResult.RejectedBeforeWrite);
            _initialWatchStarted = true;
            var result = new TaskCompletionSource<TerminalUserInputResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Enqueue(new(authored, _generation, _clock.GetTimestamp(), attachment, result));
            _heldBytes += authored.Length;
            if (!_worker)
            {
                _worker = true;
                _startupDrain = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = Task.Run(DrainAsync);
            }
            return result.Task;
        }
    }

    // Chunked clipboard input may use the established native writer, but
    // must not bypass an earlier startup submission or revive a retired owner.
    internal ValueTask<bool> CanStartOwnedChunkPasteAsync(CancellationToken attachment) =>
        CanStartOwnedChunkPasteAsync(attachment, null);

    internal async ValueTask<bool> WaitForOwnedChunkPasteAsync(CancellationToken attachment)
    {
        Task? pending;
        int generation;
        lock (_gate)
        {
            if (attachment.IsCancellationRequested || lifetime.IsCancellationRequested) return false;
            pending = _startupDrain?.Task;
            generation = _generation;
        }
        if (pending is not null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(attachment, lifetime);
            try { await pending.WaitAsync(_limit, _clock, linked.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or TimeoutException) { return false; }
        }
        return await CanStartOwnedChunkPasteAsync(attachment, generation).ConfigureAwait(false);
    }

    private async ValueTask<bool> CanStartOwnedChunkPasteAsync(CancellationToken attachment, int? expectedGeneration)
    {
        bool Unavailable() => attachment.IsCancellationRequested || lifetime.IsCancellationRequested ||
            _worker || _held.Count != 0 || (expectedGeneration is { } expected && expected != _generation);
        int generation;
        lock (_gate)
        {
            if (Unavailable()) return false;
            if (_sawRaw) return true;
            generation = _generation;
        }

        using var probeLifetime = CancellationTokenSource.CreateLinkedTokenSource(attachment, lifetime);
        if (await ReadModeAsync(probeLifetime.Token).ConfigureAwait(false) != NativePtyInputMode.Noncanonical)
            return false;

        lock (_gate)
        {
            if (Unavailable() || generation != _generation) return false;
            Volatile.Write(ref _sawRaw, true);
            return true;
        }
    }

    internal void DiscardPending()
    {
        lock (_gate)
        {
            _generation++;
            while (_held.TryDequeue(out var held))
                held.Completion.TrySetResult(TerminalUserInputResult.ClosedBeforeWrite);
            _heldBytes = 0;
        }
    }

    // Called only under _gate. Preserve order and budget for every other
    // visit, including unowned startup submissions. No global discard on
    // view detach and no token registration retaining the retired canvas.
    private void PruneRetiredAttachments()
    {
        var count = _held.Count;
        for (var index = 0; index < count; index++)
        {
            var held = _held.Dequeue();
            if (!held.Attachment.IsCancellationRequested)
            {
                _held.Enqueue(held);
                continue;
            }
            _heldBytes -= held.Bytes.Length;
            held.Completion.TrySetResult(TerminalUserInputResult.ClosedBeforeWrite);
        }
    }

    private bool OwnsStartupInput(int generation, CancellationToken attachment) =>
        generation == Volatile.Read(ref _generation) && !attachment.IsCancellationRequested;

    private async Task ObserveShortAsync()
    {
        try
        {
            var started = _clock.GetTimestamp();
            while (!lifetime.IsCancellationRequested && _clock.GetElapsedTime(started) < _limit)
            {
                // Deferred input has its own faster watcher; don't send duplicate probes.
                lock (_gate) if (_sawRaw || _worker) return;
                if (await ReadModeAsync(lifetime).ConfigureAwait(false) == NativePtyInputMode.Noncanonical)
                {
                    lock (_gate) Volatile.Write(ref _sawRaw, true);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), _clock, lifetime).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private async Task DrainAsync()
    {
        var restart = false;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                Held? ready = null;
                lock (_gate)
                {
                    PruneRetiredAttachments();
                    while (_held.TryPeek(out var old) && _clock.GetElapsedTime(old.Since) >= _limit)
                    {
                        _held.Dequeue();
                        _heldBytes -= old.Bytes.Length;
                        old.Completion.TrySetResult(TerminalUserInputResult.RejectedBeforeWrite);
                    }
                    if (_held.Count == 0) break;
                    if (_sawRaw)
                    {
                        ready = _held.Dequeue();
                        _heldBytes -= ready.Bytes.Length;
                    }
                }
                if (ready is { } item)
                {
                    bool Current() => OwnsStartupInput(item.Generation, item.Attachment);
                    var result = Current()
                        ? await write(item.Bytes, Current, lifetime).ConfigureAwait(false)
                        : TerminalUserInputResult.ClosedBeforeWrite;
                    item.Completion.TrySetResult(result);
                }
                else if (await ReadModeAsync(lifetime).ConfigureAwait(false) == NativePtyInputMode.Noncanonical)
                {
                    lock (_gate) Volatile.Write(ref _sawRaw, true);
                }
                else await Task.Delay(TimeSpan.FromMilliseconds(250), _clock, lifetime).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                if (lifetime.IsCancellationRequested) DiscardPending();
                else if (_held.Count > 0) restart = true;
                if (!restart)
                {
                    _worker = false;
                    _startupDrain?.TrySetResult();
                    _startupDrain = null;
                }
            }
            if (restart) _ = Task.Run(DrainAsync);
        }
    }

    private async ValueTask<NativePtyInputMode> ReadModeAsync(CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(300));
        try { return await probe(budget.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        { return NativePtyInputMode.Unknown; }
    }
}
