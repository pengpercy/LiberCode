using Avalonia.Threading;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly SemaphoreSlim _sidebarSearchHistorySerial = new(1, 1);
    private readonly List<string> _sidebarSearchSessionHistory = [];
    private readonly HashSet<string> _hiddenUnclearedSidebarHistory = new(StringComparer.Ordinal);
    private IReadOnlyList<string>? _lastSidebarSearchHistoryRead;
    private IReadOnlyList<string> _recentSidebarSearches = [];
    private string? _latestSidebarSearchVisit;
    private bool _rememberUnknownClearBaseline;
    private bool _observingSidebarSearchHistory;
    private long _sidebarSearchClearEpoch;
    private long _acceptedSidebarSearchClearEpoch;

    public IReadOnlyList<string> RecentSidebarSearches => _recentSidebarSearches;
    public bool HasRecentSidebarSearches => _recentSidebarSearches.Count > 0;

    private bool CanUseSidebarSearchHistory =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsStaticPreview && !IsImportedPreview;

    internal void StartSidebarSearchHistoryObservation()
    {
        if (_observingSidebarSearchHistory || !CanUseSidebarSearchHistory) return;
        _observingSidebarSearchHistory = true;
        SqliteOrchestrationEngine.SidebarSearchHistoryChanged += OnSidebarSearchHistoryChanged;
        _ = RefreshRecentSidebarSearchesAsync();
    }

    internal void StopSidebarSearchHistoryObservation()
    {
        if (!_observingSidebarSearchHistory) return;
        _observingSidebarSearchHistory = false;
        SqliteOrchestrationEngine.SidebarSearchHistoryChanged -= OnSidebarSearchHistoryChanged;
    }

    // A typed write from any window in this app is observed without polling.
    // Reopening/focusing the search surface also refreshes independently.
    private void OnSidebarSearchHistoryChanged(SqliteOrchestrationEngine origin, bool isClear)
    {
        if (PersistentEngine is not { } observed || !observed.SharesSidebarSearchHistoryWith(origin)) return;
        if (isClear) Interlocked.Increment(ref _sidebarSearchClearEpoch);
        Dispatcher.UIThread.Post(() =>
        {
            if (_observingSidebarSearchHistory && CanUseSidebarSearchHistory)
                _ = ReadRecentSidebarSearchesAsync(observed);
        });
    }

    internal Task RefreshRecentSidebarSearchesAsync() =>
        PersistentEngine is { } store && CanUseSidebarSearchHistory
            ? ReadRecentSidebarSearchesAsync(store) : Task.CompletedTask;

    private async Task ReadRecentSidebarSearchesAsync(SqliteOrchestrationEngine store)
    {
        await _sidebarSearchHistorySerial.WaitAsync();
        try
        {
            if (!CanUseSidebarSearchHistory || !ReferenceEquals(PersistentEngine, store)) return;
            AcceptPendingSidebarSearchHistoryClear();
            var observedEpoch = _acceptedSidebarSearchClearEpoch;
            var stored = await Task.Run(store.ReadSidebarSearchHistory);
            if (!CanUseSidebarSearchHistory || !ReferenceEquals(PersistentEngine, store)) return;
            AcceptPendingSidebarSearchHistoryClear();
            if (observedEpoch == _acceptedSidebarSearchClearEpoch && stored is not null)
                AcceptSidebarSearchHistoryRead(stored);
            PublishRecentSidebarSearches();
        }
        finally { _sidebarSearchHistorySerial.Release(); }
    }

    internal void DismissSidebarSearch()
    {
        var query = SearchQuery;
        SearchQuery = "";
        _ = RememberRecentSidebarSearchAsync(query);
    }

    internal void ApplyRecentSidebarSearch(string query)
    {
        if (CanUseSidebarSearchHistory && RecentSidebarSearches.Contains(query, StringComparer.Ordinal))
            SearchQuery = query;
    }

    private async Task RememberRecentSidebarSearchAsync(string query)
    {
        if (!CanUseSidebarSearchHistory ||
            SqliteOrchestrationEngine.NormalizeSidebarSearchHistoryQuery(query) is not { } clean) return;
        await _sidebarSearchHistorySerial.WaitAsync();
        try
        {
            if (!CanUseSidebarSearchHistory) return;
            AcceptPendingSidebarSearchHistoryClear();
            var observedEpoch = _acceptedSidebarSearchClearEpoch;
            var store = PersistentEngine;
            var saved = store is null ? null : await Task.Run(() => store.RememberSidebarSearchQuery(clean));
            if (!CanUseSidebarSearchHistory || !ReferenceEquals(PersistentEngine, store)) return;

            AcceptPendingSidebarSearchHistoryClear();
            if (observedEpoch != _acceptedSidebarSearchClearEpoch)
            {
                // A peer clear invalidates a possibly older read/write result.
                // Its queued refresh will load the durable post-clear state.
                PublishRecentSidebarSearches();
                return;
            }

            _latestSidebarSearchVisit = clean;
            _hiddenUnclearedSidebarHistory.Remove(clean);
            _sidebarSearchSessionHistory.Remove(clean);
            if (saved is null)
            {
                _sidebarSearchSessionHistory.Insert(0, clean);
                if (_sidebarSearchSessionHistory.Count > SqliteOrchestrationEngine.SidebarSearchHistoryLimit)
                    _sidebarSearchSessionHistory.RemoveAt(_sidebarSearchSessionHistory.Count - 1);
            }
            else
            {
                AcceptSidebarSearchHistoryRead(saved);
                // A failed prior clear may not have seen the durable baseline.
                // A query genuinely re-entered after it must still remain visible.
                _hiddenUnclearedSidebarHistory.Remove(clean);
            }
            PublishRecentSidebarSearches();
        }
        finally { _sidebarSearchHistorySerial.Release(); }
    }

    internal async Task ClearRecentSidebarSearchesAsync()
    {
        if (!CanUseSidebarSearchHistory) return;
        // Clear History also clears the current filter, without recording it.
        SearchQuery = "";
        await _sidebarSearchHistorySerial.WaitAsync();
        try
        {
            if (!CanUseSidebarSearchHistory) return;
            AcceptPendingSidebarSearchHistoryClear();
            _sidebarSearchSessionHistory.Clear();
            _latestSidebarSearchVisit = null;
            if (_lastSidebarSearchHistoryRead is { } prior) _hiddenUnclearedSidebarHistory.UnionWith(prior);
            else _rememberUnknownClearBaseline = true;
            PublishRecentSidebarSearches();
            var store = PersistentEngine;
            if (store is not null && await Task.Run(store.TryClearSidebarSearchHistory) &&
                CanUseSidebarSearchHistory && ReferenceEquals(PersistentEngine, store))
                AcceptSidebarSearchHistoryClear();
        }
        finally { _sidebarSearchHistorySerial.Release(); }
    }

    private void AcceptSidebarSearchHistoryRead(IReadOnlyList<string> value)
    {
        if (value.Count == 0 && _lastSidebarSearchHistoryRead is { Count: > 0 })
        {
            AcceptSidebarSearchHistoryClear();
            return;
        }

        if (_rememberUnknownClearBaseline)
        {
            _hiddenUnclearedSidebarHistory.UnionWith(value);
            _rememberUnknownClearBaseline = false;
        }
        _lastSidebarSearchHistoryRead = value;
        _sidebarSearchSessionHistory.RemoveAll(query => value.Contains(query, StringComparer.Ordinal));
        if (_latestSidebarSearchVisit is { } recent &&
            !_sidebarSearchSessionHistory.Contains(recent, StringComparer.Ordinal) &&
            !value.Contains(recent, StringComparer.Ordinal))
            _latestSidebarSearchVisit = null;
    }

    private void AcceptPendingSidebarSearchHistoryClear()
    {
        var latest = Interlocked.Read(ref _sidebarSearchClearEpoch);
        if (latest == _acceptedSidebarSearchClearEpoch) return;
        _acceptedSidebarSearchClearEpoch = latest;
        AcceptSidebarSearchHistoryClear();
    }

    private void AcceptSidebarSearchHistoryClear()
    {
        _sidebarSearchSessionHistory.Clear();
        _hiddenUnclearedSidebarHistory.Clear();
        _lastSidebarSearchHistoryRead = [];
        _latestSidebarSearchVisit = null;
        _rememberUnknownClearBaseline = false;
    }

    private void PublishRecentSidebarSearches()
    {
        var next = (_sidebarSearchSessionHistory.Count > 0 && _latestSidebarSearchVisit is { } recent ? new[] { recent } : [])
            .Concat(_sidebarSearchSessionHistory)
            .Concat(_lastSidebarSearchHistoryRead ?? [])
            .Where(query => !_hiddenUnclearedSidebarHistory.Contains(query))
            .Distinct(StringComparer.Ordinal)
            .Take(SqliteOrchestrationEngine.SidebarSearchHistoryLimit)
            .ToArray();
        if (next.SequenceEqual(_recentSidebarSearches, StringComparer.Ordinal)) return;
        _recentSidebarSearches = Array.AsReadOnly(next);
        OnPropertyChanged(nameof(RecentSidebarSearches));
        OnPropertyChanged(nameof(HasRecentSidebarSearches));
    }
}
