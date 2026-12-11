using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class SidebarSearchRow(
    ThreadRow row, string hint, string hintText, ThreadSearchQuery query, ThreadMessageHit? message = null) : ObservableObject
{
    public ThreadRow Row { get; } = row;
    public string Hint { get; } = hint;
    public string HintText { get; } = hintText;
    public ThreadSearchQuery Query { get; } = query;
    public ThreadMessageHit? Message { get; } = message;
    public bool HasHint => Hint.Length > 0;

    [ObservableProperty]
    private bool _isHighlighted;
}

public sealed partial class MainWindowViewModel
{
    private const int OlderSettledSearchLimit = 12;
    private const int SidebarMessageSearchLimit = 50;
    private CancellationTokenSource? _sidebarSearch;
    private ThreadSearchEntry[] _lastSearchEntries = [];
    private string? _highlightedSearchThread;

    internal event Action? SidebarSearchFocusRequested;
    public ObservableCollection<SidebarSearchRow> SearchResults { get; } = [];
    public bool IsSearchingThreads => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool ShowSearchStatus => IsSearchingThreads && SearchResults.Count == 0;
    public string SearchStatus => UiText.T(IsSearchingMessages ? "正在搜索会话消息…" : "无匹配会话");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchingThreads))]
    private string _searchQuery = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchStatus))]
    private bool _isSearchingMessages;

    [RelayCommand]
    private void OpenSearch()
    {
        CloseOverlay();
        IsSidebarOpen = true;
        SidebarSearchFocusRequested?.Invoke();
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = "";

    partial void OnSearchQueryChanged(string value)
    {
        _highlightedSearchThread = null;
        RefreshSidebarSearch(reset: true);
    }

    private void RefreshSidebarSearch(bool reset = false)
    {
        if (!IsSearchingThreads)
        {
            CancelSidebarSearch();
            _lastSearchEntries = [];
            SearchResults.Clear();
            IsSearchingMessages = false;
            OnPropertyChanged(nameof(ShowSearchStatus));
            return;
        }
        var entries = Threads.Where(IsInSidebarSearchScope).Select(thread =>
        {
            var row = ToThreadRow(thread);
            return new ThreadSearchEntry(thread, row.Title, row.Project.Name, row.Branch, row.PullRequestLabel);
        }).ToArray();
        if (!reset && _lastSearchEntries.SequenceEqual(entries)) return;
        _lastSearchEntries = entries;
        CancelSidebarSearch();

        var query = new ThreadSearchQuery(SearchQuery);
        var metadata = query.RankMetadata(entries, ThreadSearchQuery.SidebarTitleLimit);
        var matched = metadata.Select(hit => hit.Entry.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
        var olderSettled = metadata.Count == ThreadSearchQuery.SidebarTitleLimit
            ? OlderSettledSearchScope(entries) : new HashSet<string>(StringComparer.Ordinal);
        // A title-only result pushed below the ordinary quota cannot be
        // recovered by matching transcripts. Add a separate, bounded slice
        // from the old settled conversations in this exact sidebar scope.
        var olderTitles = query.RankMetadata(entries.Where(entry => olderSettled.Contains(entry.Thread.ThreadId) &&
                !matched.Contains(entry.Thread.ThreadId)).ToArray()).Where(hit => hit.Field == ThreadSearchField.Title)
            .Take(OlderSettledSearchLimit).ToArray();
        SearchResults.Clear();
        foreach (var hit in metadata.Concat(olderTitles))
        {
            matched.Add(hit.Entry.Thread.ThreadId);
            SearchResults.Add(new(ToThreadRow(hit.Entry.Thread), FieldLabel(hit.Field),
                hit.Field == ThreadSearchField.Title ? "" : hit.Text, query));
        }

        IsSearchingMessages = query.CanSearchMessages && matched.Count < entries.Length;
        if (IsSearchingMessages)
        {
            var source = new CancellationTokenSource();
            _sidebarSearch = source;
            _ = CompleteMessageSearchAsync(entries.Where(entry => !matched.Contains(entry.Thread.ThreadId)).ToArray(),
                query, source, olderSettled, OlderSettledSearchLimit - olderTitles.Length);
        }
        KeepSearchHighlight();
        OnPropertyChanged(nameof(ShowSearchStatus));
    }

    private HashSet<string> OlderSettledSearchScope(ThreadSearchEntry[] alreadyScopedEntries)
    {
        // The native shelf is paged by count, not by a server's wall-clock
        // horizon. Use the first shelf page's strictly older settled dates
        // and do not guess from general activity on legacy undated rows.
        var localProjects = Projects.Where(project => !project.IsRemote).Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
        var dated = alreadyScopedEntries.Where(entry => entry.Thread.IsSettled && localProjects.Contains(entry.Thread.ProjectId))
            .Select(entry => (Thread: entry.Thread, Date: _threadUiStates.GetValueOrDefault(entry.Thread.ThreadId)?.SettledAt))
            .Where(row => row.Date is not null).ToArray();
        var cutoff = dated.Where(row => !row.Thread.IsPinned).Select(row => row.Date!.Value)
            .OrderByDescending(date => date).Skip(ShelfInitialCount - 1).Select(date => (DateTimeOffset?)date).FirstOrDefault();
        return cutoff is { } before
            ? dated.Where(row => row.Date < before).Select(row => row.Thread.ThreadId).ToHashSet(StringComparer.Ordinal)
            : new(StringComparer.Ordinal);
    }

    private async Task CompleteMessageSearchAsync(ThreadSearchEntry[] entries, ThreadSearchQuery query, CancellationTokenSource source,
        HashSet<string> olderSettled, int olderMessageLimit)
    {
        using (source)
        {
            var token = source.Token;
            try
            {
                // Metadata updates immediately. Match the loaded transcript off the UI thread after T3's debounce interval.
                await Task.Delay(120, token);
                var matches = await Task.Run(() => entries.Select(entry =>
                {
                    var hits = query.FindMessages(entry.Thread, token).ToArray();
                    // Keep transcript matches ahead of attachment names at equal quality.
                    // Within each group prefer the user, then the newest matching turn.
                    var best = hits.Reverse().OrderByDescending(hit => hit.Quality)
                        .ThenBy(hit => hit.AttachmentIndex is not null).ThenByDescending(hit => hit.IsUser).FirstOrDefault();
                    return (Entry: entry, Hit: best, Count: hits.Count(hit => hit.Quality == best?.Quality));
                }).Where(result => result.Hit is not null).OrderByDescending(result => result.Hit!.Quality)
                    .ThenBy(result => ThreadSearchQuery.IsUntouchedAutomation(result.Entry.Thread))
                    .ThenByDescending(result => result.Count).ToArray(), token);
                if (_sidebarSearch != source) return;
                bool IsOlder(ThreadSearchEntry entry) => olderSettled.Contains(entry.Thread.ThreadId);
                var supplementalMessages = matches.Where(result => IsOlder(result.Entry)).Take(olderMessageLimit).ToArray();
                var used = supplementalMessages.Select(result => result.Entry.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
                // Keep exact same-scope transcript matching. Those not in the
                // supplemental slice can still fill the ordinary message quota.
                var ordinaryMessages = matches.Where(result => !used.Contains(result.Entry.Thread.ThreadId))
                    .Take(SidebarMessageSearchLimit);
                foreach (var (entry, hit, _) in supplementalMessages.Concat(ordinaryMessages))
                {
                    if (!IsInSidebarSearchScope(entry.Thread)) continue;
                    SearchResults.Add(new(ToThreadRow(entry.Thread), UiText.T(hit!.AttachmentIndex is not null ? "文件" :
                        hit.IsUser ? "你" : "智能体"), hit.Snippet, query, hit));
                }
                KeepSearchHighlight();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (_sidebarSearch == source)
                {
                    _sidebarSearch = null;
                    IsSearchingMessages = false;
                    OnPropertyChanged(nameof(ShowSearchStatus));
                }
            }
        }
    }

    private void CancelSidebarSearch()
    {
        _sidebarSearch?.Cancel();
        _sidebarSearch = null;
    }

    private static string FieldLabel(ThreadSearchField field) => UiText.T(field switch
    {
        ThreadSearchField.Branch => "分支",
        ThreadSearchField.PullRequest => "拉取请求",
        ThreadSearchField.Project => "项目",
        ThreadSearchField.Device => "设备",
        ThreadSearchField.Reference => "会话 ID",
        _ => ""
    });

    private void KeepSearchHighlight()
    {
        var row = SearchResults.FirstOrDefault(item => item.Row.Thread.ThreadId == _highlightedSearchThread);
        HighlightSearchResult(row ?? SearchResults.FirstOrDefault());
    }

    private void HighlightSearchResult(SidebarSearchRow? result)
    {
        if (result is null) return;
        _highlightedSearchThread = result.Row.Thread.ThreadId;
        foreach (var row in SearchResults)
            row.IsHighlighted = row == result;
    }

    internal SidebarSearchRow? MoveSearchHighlight(int direction)
    {
        if (SearchResults.Count == 0) return null;
        var current = SearchResults.FirstOrDefault(row => row.IsHighlighted);
        var index = current is null ? 0 : SearchResults.IndexOf(current);
        var result = SearchResults[(index + direction + SearchResults.Count) % SearchResults.Count];
        HighlightSearchResult(result);
        return result;
    }

    internal bool OpenHighlightedSearchResult()
    {
        if (SearchResults.FirstOrDefault(row => row.IsHighlighted) is not { } row) return false;
        OpenSearchResultCommand.Execute(row);
        return true;
    }

    private bool IsInSidebarSearchScope(ThreadRecord thread) =>
        _delegations.FindByChild(thread.ThreadId) is null &&
        IsInSidebarProjectAndArchiveScope(thread) && IsInSidebarTagScope(thread.ThreadId);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenSearchResultAsync(SidebarSearchRow result)
    {
        if (!SearchResults.Contains(result) || !IsInSidebarSearchScope(result.Row.Thread)) return;
        HighlightSearchResult(result);
        var query = SearchQuery;
        if (!await SelectSidebarThread(result.Row)) return;
        if (result.Message is { } match)
            OpenThreadFindAt(query, match, result.Query.LiteralQuery);
    }
}
