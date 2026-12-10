namespace LiberCode.Providers;

internal readonly record struct ProviderModelChannelKey(string Prefix, string Package, bool IsCask);

internal readonly record struct ProviderModelVersionObservation(bool SourceConfirmed, Version? Latest);

// Holds metadata only. The lookup owns its time budget; cancellation belongs to each waiter.
internal sealed class ProviderModelVersionCache(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<ProviderModelChannelKey, Entry> _entries = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private sealed class Entry
    {
        internal DateTimeOffset? Checked;
        internal Version? Latest;
        internal Version? LastKnown;
        internal TaskCompletionSource<Snapshot>? Pending;
    }

    private readonly record struct Snapshot(Version? Latest, Version? LastKnown)
    {
        internal Version? Choose(bool staleFallback) => Latest ?? (staleFallback ? LastKnown : null);
    }

    internal async Task<Version?> GetAsync(ProviderModelChannelKey key,
        Func<Task<ProviderModelVersionObservation>> lookup, CancellationToken ct = default, bool staleFallback = false)
    {
        ct.ThrowIfCancellationRequested();
        Entry entry;
        TaskCompletionSource<Snapshot> pending;
        var start = false;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out entry!))
                _entries[key] = entry = new Entry();

            var now = _clock.GetUtcNow();
            if (entry.Checked is { } time && now >= time &&
                now - time < TimeSpan.FromMinutes(entry.Latest is null ? 5 : 60))
                return new Snapshot(entry.Latest, entry.LastKnown).Choose(staleFallback);

            if (entry.Pending is { } existing)
                pending = existing;
            else
            {
                pending = entry.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                start = true;
            }
        }

        if (start) _ = RefreshAsync(entry, pending, lookup);
        return (await pending.Task.WaitAsync(ct).ConfigureAwait(false)).Choose(staleFallback);
    }

    private async Task RefreshAsync(Entry entry, TaskCompletionSource<Snapshot> pending,
        Func<Task<ProviderModelVersionObservation>> lookup)
    {
        try
        {
            var observed = await lookup().ConfigureAwait(false);
            lock (_gate)
            {
                if (observed.SourceConfirmed)
                {
                    entry.Checked = _clock.GetUtcNow();
                    entry.Latest = observed.Latest;
                    entry.LastKnown = observed.Latest ?? entry.LastKnown;
                }
                else
                {
                    // Failed provenance must never reuse the old advisory.
                    entry.Checked = null;
                    entry.Latest = entry.LastKnown = null;
                }

                entry.Pending = null;
                pending.SetResult(new(entry.Latest, entry.LastKnown));
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                entry.Pending = null;
                pending.SetException(error);
                // The owner and all other waiters may already have detached.
                _ = pending.Task.Exception;
            }
        }
    }
}
