using System.Runtime.InteropServices;

namespace LiberCode.Providers;

// One monotonic deadline per submitted preview prompt. Permission waits are
// not provider silence; a callback queued before progress may not retire it.
internal sealed class AcpPromptInactivity : IAsyncDisposable
{
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(15);
    private readonly Func<TimeSpan> _awakeNow;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _read;
    private readonly ITimer _alarm;
    private TimeSpan _lastProgress;
    private bool _paused;
    private bool _expired;

    internal AcpPromptInactivity(TimeProvider time, CancellationToken request, Func<TimeSpan>? awakeNow = null)
    {
        // The scheduler may wake after suspend. Budget only the time the
        // provider could execute; QPC on Windows includes suspended time.
        _awakeNow = awakeNow ?? (ReferenceEquals(time, TimeProvider.System) && OperatingSystem.IsWindows()
            ? WindowsAwakeNow : () => time.GetElapsedTime(0));
        _read = CancellationTokenSource.CreateLinkedTokenSource(request);
        _lastProgress = _awakeNow();
        _alarm = time.CreateTimer(static state => ((AcpPromptInactivity)state!).Check(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _alarm.Change(Budget, Timeout.InfiniteTimeSpan);
    }

    internal CancellationToken ReadToken => _read.Token;
    internal bool Expired { get { lock (_gate) return _expired; } }

    internal void ObserveProgress()
    {
        lock (_gate)
        {
            if (_expired) return;
            _paused = false;
            _lastProgress = _awakeNow();
            _alarm.Change(Budget, Timeout.InfiniteTimeSpan);
        }
    }

    internal void Pause()
    {
        lock (_gate)
        {
            _paused = true;
            _alarm.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void Check()
    {
        lock (_gate)
        {
            if (_expired || _paused || _read.IsCancellationRequested) return;
            var remaining = Budget - (_awakeNow() - _lastProgress);
            if (remaining > TimeSpan.Zero)
            {
                _alarm.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            _expired = true;
        }
        _read.Cancel();
    }

    private static TimeSpan WindowsAwakeNow()
    {
        QueryUnbiasedInterruptTimePrecise(out var awakeTicks);
        // The Windows documented unit is already 100 nanoseconds.
        return TimeSpan.FromTicks((long)awakeTicks);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void QueryUnbiasedInterruptTimePrecise(out ulong unbiasedTime);

    public async ValueTask DisposeAsync()
    {
        await _alarm.DisposeAsync().ConfigureAwait(false);
        _read.Dispose();
    }
}
