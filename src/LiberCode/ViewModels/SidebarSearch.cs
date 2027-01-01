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
    private SidebarMessageOrder? _messageOrder;
    private (string[] Projects, string? Tag, string[] Hidden)? _messageScope;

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
    private void ClearSearch() => DismissSidebarSearch();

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
            _messageOrder = null;
            _messageScope = null;
            SearchResults.Clear();
            IsSearchingMessages = false;
            OnPropertyChanged(nameof(ShowSearchStatus));
            return;
        }
        // These filter arrays are replaced, never mutated, on a scope change.
        var scope = (_projectFilter, _sidebarTagFilter, _sidebarHiddenTags);
        var keep = !reset && _messageScope == scope;
        var mounted = new Dictionary<string, SidebarSearchRow>(StringComparer.Ordinal);
        if (keep)
            foreach (var row in SearchResults) mounted.TryAdd(row.Row.Thread.ThreadId, row);
        var samePresentation = true;
        var entries = Threads.Where(IsInSidebarSearchScope).Select(thread =>
        {
            var row = ToThreadRow(thread);
            if (mounted.TryGetValue(thread.ThreadId, out var old) &&
                (!SameSearchPresentation(old.Row, row) || old.Message is { } message &&
                    old.HintText != SidebarMessageHint(thread, old.Query, message)))
                samePresentation = false;
            return new ThreadSearchEntry(thread, row.Title, row.Project.Name, row.Branch, row.PullRequestLabel);
        }).ToArray();
        if (!keep)
        {
            _messageScope = scope;
            _messageOrder = null;
            _highlightedSearchThread = null;
        }
        else if (samePresentation && _lastSearchEntries.SequenceEqual(entries) &&
            _lastSearchEntries.Zip(entries).All(pair => ReferenceEquals(pair.First.Thread, pair.Second.Thread))) return;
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
        var rows = new List<SidebarSearchRow>();
        foreach (var hit in metadata.Concat(olderTitles))
        {
            matched.Add(hit.Entry.Thread.ThreadId);
            var row = ToThreadRow(hit.Entry.Thread);
            var hint = FieldLabel(hit.Field);
            var text = hit.Field == ThreadSearchField.Title ? "" : hit.Text;
            rows.Add(mounted.TryGetValue(row.Thread.ThreadId, out var old) && old.Message is null &&
                old.Hint == hint && old.HintText == text && SameSearchPresentation(old.Row, row)
                ? old : new(row, hint, text, query));
        }

        IsSearchingMessages = query.CanSearchMessages && matched.Count < entries.Length;
        if (!IsSearchingMessages) _messageOrder = null;
        if (_messageOrder is not null)
        {
            // Retain only still-mounted message hits for these same loaded
            // records. No synchronous transcript search or extra disk read.
            var owners = SearchOwners();
            var retained = SearchResults.Where(r => r.Message is not null && !matched.Contains(r.Row.Thread.ThreadId) &&
                OwnsSearchRow(r.Row, owners)).ToArray();
            var reserved = Math.Min(OlderSettledSearchLimit - olderTitles.Length,
                retained.Count(r => olderSettled.Contains(r.Row.Thread.ThreadId)));
            foreach (var result in retained.Take(SidebarMessageSearchLimit + SidebarMessageOrder.LateRoom + reserved))
            {
                // Branch and worktree metadata can change even on the same
                // transcript object. Do not leave a stale hover card mounted.
                var prior = result.Row;
                var current = ToThreadRow(prior.Thread);
                var hintText = SidebarMessageHint(current.Thread, query, result.Message!);
                rows.Add(SameSearchPresentation(prior, current) && result.HintText == hintText ? result :
                    new(current, result.Hint, hintText, query, result.Message));
            }
        }
        SyncVisibleRows(SearchResults, rows);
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
                var owners = SearchOwners();
                var previous = SearchResults.Where(r => r.Message is not null && OwnsSearchRow(r.Row, owners))
                    .ToDictionary(r => r.Row.Thread.ThreadId, StringComparer.Ordinal);
                var rows = SearchResults.Where(r => r.Message is null).ToList();
                var supplemental = matches.Where(m => olderSettled.Contains(m.Entry.Thread.ThreadId))
                    .Take(olderMessageLimit).ToArray();
                var used = supplemental.Select(m => m.Entry.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
                // Preserve the existing older-settled admission quota but lock
                // both groups together. A new older hit must not push an
                // already shown ordinary (or older) target out of place.
                var ordinary = matches.Where(m => !used.Contains(m.Entry.Thread.ThreadId))
                    .Where((m, index) => index < SidebarMessageSearchLimit + SidebarMessageOrder.LateRoom ||
                        previous.ContainsKey(m.Entry.Thread.ThreadId));
                var candidates = supplemental.Concat(ordinary)
                    .Where(m => ReferenceEquals(owners.GetValueOrDefault(m.Entry.Thread.ThreadId), m.Entry.Thread) &&
                        IsInSidebarSearchScope(m.Entry.Thread)).ToArray();
                var ranked = candidates.Select(m => m.Entry.Thread.ThreadId).ToArray();
                // Native search has one transcript batch; its first complete
                // ranking settles immediately. Later same-query refreshes lock.
                var limit = SidebarMessageSearchLimit + ranked.Count(used.Contains);
                var order = SidebarMessageOrder.Next(_messageOrder, SearchQuery, ranked, limit,
                    locked: _messageOrder is not null, stillVisible: previous.Keys.ToHashSet(StringComparer.Ordinal));
                _messageOrder = order;
                var byId = candidates.ToDictionary(m => m.Entry.Thread.ThreadId, StringComparer.Ordinal);
                foreach (var key in order.Keys.Take(order.Shown))
                {
                    var hit = byId[key].Hit!;
                    var current = ToThreadRow(byId[key].Entry.Thread);
                    var hintText = SidebarMessageHint(current.Thread, query, hit);
                    rows.Add(previous.TryGetValue(key, out var old) && old.Message == hit &&
                        old.HintText == hintText && ReferenceEquals(old.Row.SnoozeWakeClaim, current.SnoozeWakeClaim) ? old :
                        new(current, UiText.T(hit.AttachmentIndex is not null ? "文件" :
                            hit.IsUser ? "你" : "智能体"), hintText, query, hit));
                }
                SyncVisibleRows(SearchResults, rows);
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

    // A short, fully shown ordinary assistant code/glob caption can reuse
    // the exact native transcript projection. Leave the ranked hit, its
    // snippet receipt, index, and Find/navigation untouched.
    private string SidebarMessageHint(ThreadRecord thread, ThreadSearchQuery query, ThreadMessageHit hit)
    {
        if (hit.IsUser || hit.AttachmentIndex is not null || thread.Status != ThreadStatus.Completed ||
            thread.InteractionMode != InteractionMode.Default || !ReferenceEquals(UniqueThreadVisitOwner(thread.ThreadId), thread) ||
            LocalThreadVisit(thread) is null || SearchQuery != query.LiteralQuery || query.LiteralQuery.Length is < 3 or > 32 ||
            !query.LiteralQuery.All(char.IsAsciiLetterOrDigit)) return hit.Snippet;
        var turns = thread.Turns.Where(turn => turn.TurnId == hit.TurnId).Take(2).ToArray();
        if (turns.Length != 1 || turns[0] is not { IsInherited: false, ReferencedFiles.Count: 0,
                Execution: { Started: true, Status: ThreadStatus.Completed, IsAgentWake: false,
                    DeliveryRunId: null, SenderThreadId: null, ScheduledPrompt: null, ComposerQueueId: null,
                    SharedContinuation: false } execution } turn || execution.DeliveredTaskIds is { Count: > 0 } ||
            execution.NativeFollowUps is { Count: > 0 } || execution.NativeSteerMessages is { Count: > 0 } ||
            turn.Attachments is { Count: > 0 }) return hit.Snippet;
        var source = turn.WorkLog?.FinalMarkdown ?? turn.AssistantMarkdown;
        // A complete inert numeric comparison may reuse the same admitted
        // transcript projection, but not change the immutable ranked hit.
        if (turn.Activities.Count == 0 &&
            (turn.WorkLog is null || turn.WorkLog is { ProgressMessages.Count: 0, IsContinuation: false } log &&
                log.FinalMarkdown == turn.AssistantMarkdown) &&
            query.LiteralQuery.All(char.IsAsciiLetter) &&
            TranscriptMarkdown.LiteralNumericExponentOffset(source) is { } exponent)
        {
            var expectedLegacy = source.Replace("**", "", StringComparison.Ordinal)
                .Replace("`", "", StringComparison.Ordinal).Replace("  ", " ", StringComparison.Ordinal);
            if (!string.Equals(expectedLegacy, hit.Snippet, StringComparison.Ordinal)) return hit.Snippet;
            // The lexical receipt has proved exactly two code ticks, a
            // spaced operator and one ordinary real bold word after it.
            var codeStart = source.IndexOf('`');
            var codeEnd = source.LastIndexOf('`');
            var boldStart = source.IndexOf("**", exponent + 2, StringComparison.Ordinal);
            var boldEnd = source.LastIndexOf("**", StringComparison.Ordinal);
            if (codeStart < 0 || codeEnd <= codeStart || codeEnd >= exponent ||
                boldStart <= exponent + 2 || boldEnd <= boldStart) return hit.Snippet;
            var numericExpected = source.Remove(boldEnd, 2).Remove(boldStart, 2)
                .Remove(codeEnd, 1).Remove(codeStart, 1);
            var visible = ThreadFind.VisibleMarkdown(source);
            if (!string.Equals(visible, numericExpected, StringComparison.Ordinal)) return hit.Snippet;

            var oldSpans = query.HighlightSpans(hit.Snippet);
            var newSpans = query.HighlightSpans(visible);
            if (oldSpans.Count != 1 || newSpans.Count != 1) return hit.Snippet;
            var oldSpan = oldSpans[0];
            var newSpan = newSpans[0];
            // Only admit a unique ordinary term between the literal operator
            // and real emphasis. The caption recomputes its own visible
            // span; physical selection still opens the original ranked Find.
            if (newSpan.Start <= exponent || newSpan.Start + newSpan.Length > boldStart - 2 ||
                newSpan.Start != oldSpan.Start + 5 ||
                newSpan.Length != oldSpan.Length || newSpan.Length != query.LiteralQuery.Length)
                return hit.Snippet;
            var literal = visible.Substring(newSpan.Start, newSpan.Length);
            if (!string.Equals(literal, hit.Snippet.Substring(oldSpan.Start, oldSpan.Length), StringComparison.Ordinal) ||
                !string.Equals(literal, query.LiteralQuery, StringComparison.Ordinal) ||
                ThreadSearchQuery.FindQueryForMessageMatch(hit.Snippet, query.LiteralQuery) != literal ||
                ThreadSearchQuery.FindQueryForMessageMatch(visible, query.LiteralQuery) != literal ||
                !ThreadFind.Occurrences(hit.Snippet, literal).SequenceEqual([oldSpan.Start]) ||
                !ThreadFind.Occurrences(visible, literal).SequenceEqual([newSpan.Start])) return hit.Snippet;
            return visible;
        }
        if (source.Length is < 8 or > 238 || source[0] == ' ' || source[^1] == ' ' ||
            source.Contains("  ", StringComparison.Ordinal) ||
            !source.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '`' or '*' or '/' or '.' or '_' or '-'))
            return hit.Snippet;

        var start = source.IndexOf('`');
        if (start <= 1 || source[start - 1] != ' ' ||
            !TranscriptMarkdown.TryReadInlineCode(source, start, out var code, out var end) ||
            end != start + code.Length + 2 || source[end - 1] != '`' ||
            (end < source.Length && source[end] != ' ') || !IsGlob(code, relative: true)) return hit.Snippet;
        // One ordinary leading prose segment; no other code, emphasis,
        // path, link, tag, citation, or Markdown syntax is admitted here.
        if (!source[..(start - 1)].Split(' ').All(IsWord)) return hit.Snippet;
        var outside = 0;
        if (end < source.Length)
            foreach (var token in source[(end + 1)..].Split(' '))
                if (!IsWord(token) && (!IsGlob(token, relative: false) || ++outside > 1)) return hit.Snippet;
        var legacy = source.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal);
        if (!string.Equals(legacy, hit.Snippet, StringComparison.Ordinal)) return hit.Snippet;
        var projected = ThreadFind.VisibleMarkdown(source);
        var expected = source.Remove(end - 1, 1).Remove(start, 1);
        if (!string.Equals(projected, expected, StringComparison.Ordinal)) return hit.Snippet;
        // HighlightedSearchText independently measures the actual caption.
        // Require the already-ranked ordinary term to keep the exact same
        // visible occurrence before the code; do not carry any old offset.
        var before = query.HighlightSpans(hit.Snippet);
        var after = query.HighlightSpans(projected);
        return before.Count == 1 && before[0].Start + before[0].Length < start &&
            before.SequenceEqual(after) ? projected : hit.Snippet;

        static bool IsWord(string value) => value.Length > 0 && char.IsAsciiLetterOrDigit(value[0]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

        static bool IsGlob(string value, bool relative)
        {
            var marker = value.IndexOf("**/*.", StringComparison.Ordinal);
            if (marker < 0 || marker + 5 >= value.Length ||
                !value[(marker + 5)..].All(char.IsAsciiLetterOrDigit)) return false;
            if (!relative) return marker == 0;
            return marker > 1 && value[marker - 1] == '/' &&
                value[..(marker - 1)].Split('/').All(IsWord);
        }
    }

    private static bool SameSearchPresentation(ThreadRow prior, ThreadRow current) =>
        ReferenceEquals(prior.Thread, current.Thread) && ReferenceEquals(prior.Project, current.Project) &&
        ReferenceEquals(prior.SnoozeWakeClaim, current.SnoozeWakeClaim) &&
        prior.Branch == current.Branch && prior.Worktree == current.Worktree &&
        prior.CheckoutMissing == current.CheckoutMissing && prior.ProjectLabel == current.ProjectLabel;

    private Dictionary<string, ThreadRecord?> SearchOwners()
    {
        var owners = new Dictionary<string, ThreadRecord?>(Threads.Count, StringComparer.Ordinal);
        foreach (var thread in Threads)
            if (!owners.TryAdd(thread.ThreadId, thread)) owners[thread.ThreadId] = null;
        return owners;
    }

    private bool OwnsSearchRow(ThreadRow row, Dictionary<string, ThreadRecord?> owners) =>
        ReferenceEquals(owners.GetValueOrDefault(row.Thread.ThreadId), row.Thread) &&
        ReferenceEquals(Projects.FirstOrDefault(p => p.Id == row.Thread.ProjectId), row.Project) &&
        IsInSidebarSearchScope(row.Thread);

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
        var query = SearchQuery;
        bool Current() => !IsOrchestrationClosing && SearchQuery == query && SearchResults.Contains(result) &&
            OwnsSearchRow(result.Row, SearchOwners());
        if (!Current()) return;
        HighlightSearchResult(result);
        if (!await SelectThreadAfterDraftAsync(result.Row.Thread, fromSidebar: true, stillAvailable: Current) ||
            ActiveThread?.ThreadId != result.Row.Thread.ThreadId || !Current()) return;
        if (result.Message is { } match)
            OpenThreadFindAt(query, match, result.Query.LiteralQuery);
        await RememberRecentSidebarSearchAsync(query);
    }
}
