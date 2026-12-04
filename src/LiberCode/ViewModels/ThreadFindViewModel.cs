using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _threadFindSearch;
    private ThreadFindHit[] _threadFindHits = [];
    private int _threadFindIndex;
    private ChatTurnViewModel? _markedFindTurn;

    internal event Action? ThreadFindFocusRequested;
    internal string? FindRevealedWorkTurn { get; private set; }
    internal Func<int>? ThreadFindViewportIndex { get; set; }

    [ObservableProperty]
    private bool _isThreadFindOpen;

    [ObservableProperty]
    private ThreadFindHit? _activeThreadFindHit;

    [ObservableProperty]
    private string _threadFindQuery = "";

    [ObservableProperty]
    private bool _isThreadFindPending;

    public bool HasThreadFindMatches => !IsThreadFindPending && _threadFindHits.Length > 0;
    public string ThreadFindCount => string.IsNullOrWhiteSpace(ThreadFindQuery) ? "" :
        IsThreadFindPending ? UiText.T("正在查找…") :
        _threadFindHits.Length == 0 ? "0/0" : $"{_threadFindIndex + 1}/{_threadFindHits.Length}";

    [RelayCommand]
    private void OpenThreadFind()
    {
        if (ActiveThread is null) return;
        IsThreadFindOpen = true;
        if (!string.IsNullOrWhiteSpace(ThreadFindQuery)) QueueThreadFind();
        ThreadFindFocusRequested?.Invoke();
    }

    internal void OpenThreadFindAt(string query, ThreadMessageHit hit, string literalQuery)
    {
        IsThreadFindOpen = true;
        if (hit.AttachmentIndex is { } attachmentIndex)
        {
            ThreadFindQuery = literalQuery;
            QueueThreadFind(hit.TurnId, startUser: true, startAttachmentIndex: attachmentIndex);
            ThreadFindFocusRequested?.Invoke();
            return;
        }

        // The sidebar can match several separate words. Find opens on the spelling visible in the excerpt.
        var phrase = query.Trim().Trim('"', '“', '”');
        if (!ThreadFind.Occurrences(hit.Snippet, phrase).Any())
        {
            var word = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(word => word.Length).FirstOrDefault();
            if (word is not null)
            {
                var spans = new ThreadSearchQuery(word).HighlightSpans(hit.Snippet);
                phrase = spans.Count == 0 ? word : hit.Snippet.Substring(spans[0].Start, spans[0].Length);
            }
        }

        ThreadFindQuery = phrase;
        QueueThreadFind(hit.TurnId, hit.IsUser);
        ThreadFindFocusRequested?.Invoke();
    }

    partial void OnThreadFindQueryChanged(string value)
    {
        if (IsThreadFindOpen) QueueThreadFind();
    }

    private void QueueThreadFind(string? startTurn = null, bool? startUser = null, bool preserveSelection = false,
        int? startAttachmentIndex = null)
    {
        if (!IsThreadFindOpen) return;
        var owner = ActiveThread?.ThreadId;
        _threadFindSearch?.Cancel();
        _threadFindSearch = null;
        var query = ThreadFindQuery.Trim();
        var previous = preserveSelection ? ActiveThreadFindHit : null;
        if (query.Length == 0)
        {
            ClearThreadFindHits();
            return;
        }

        var viewport = _historyStart + Math.Clamp(ThreadFindViewportIndex?.Invoke() ?? 0, 0, Math.Max(0, ActiveTurns.Count - 1));
        var stored = ActiveThread?.Turns ?? [];
        var turns = stored.Take(_historyStart).Select(turn => (turn.TurnId,
                User: turn.Execution?.IsAgentWake == true ? "" : UiText.T(turn.UserMessage),
                Assistant: DemoConversation.TranslateMarkdown(turn.WorkLog?.FinalMarkdown ?? turn.AssistantMarkdown),
                Progress: turn.WorkLog?.ProgressMessages ?? [], IsLive: false, turn.ReferencedFiles,
                Attachments: turn.Execution?.IsAgentWake == true ? [] : turn.Attachments ?? []))
            .Concat(ActiveTurns.Select(turn => (turn.Record.TurnId, User: turn.IsAgentWake ? "" : turn.UserMessage,
                Assistant: turn.IsLive ? turn.StreamingText : turn.AssistantMessage,
                Progress: turn.IsLive ? turn.ProgressMessages.ToArray() : turn.ProgressMessages, turn.IsLive, turn.Record.ReferencedFiles,
                Attachments: turn.IsAgentWake ? [] : turn.SentAttachmentRecords))).ToArray();
        if (preserveSelection && startTurn is null) startTurn = previous?.TurnId;
        startTurn ??= turns.ElementAtOrDefault(viewport).TurnId;
        var source = new CancellationTokenSource();
        _threadFindSearch = source;
        IsThreadFindPending = true;
        NotifyFindCount();
        _ = RunThreadFindAsync();

        async Task RunThreadFindAsync()
        {
            using (source)
            {
                var token = source.Token;
                try
                {
                    await Task.Delay(100, token);
                    var hits = await Task.Run(() =>
                    {
                        var matches = new List<ThreadFindHit>();
                        foreach (var turn in turns)
                        {
                            token.ThrowIfCancellationRequested();
                            // Cards appear above prompt text in the user bubble.
                            matches.AddRange(ThreadFind.AttachmentHits(turn.TurnId, turn.Attachments, query));
                            Append(turn.TurnId, true, [turn.User]);
                            for (var progress = 0; progress < turn.Progress.Count; progress++)
                                Append(turn.TurnId, false,
                                    ThreadFind.VisibleMarkdownBlocks(DemoConversation.TranslateMarkdown(turn.Progress[progress].Markdown), turn.ReferencedFiles), progress);
                            Append(turn.TurnId, false, turn.IsLive ? [turn.Assistant] : ThreadFind.VisibleMarkdownBlocks(turn.Assistant, turn.ReferencedFiles));
                        }
                        return matches.ToArray();

                        void Append(string id, bool isUser, IEnumerable<string> blocks, int? progress = null)
                        {
                            var occurrence = 0;
                            var blockOffset = 0;
                            foreach (var block in blocks)
                            {
                                token.ThrowIfCancellationRequested();
                                foreach (var offset in ThreadFind.Occurrences(block, query))
                                    matches.Add(new(id, isUser, occurrence++, blockOffset + offset, progress));
                                blockOffset += block.Length + 1;
                            }
                        }
                    }, token);
                    if (_threadFindSearch != source || !IsThreadFindOpen || ActiveThread?.ThreadId != owner) return;
                    if (hits.Length == 0)
                    {
                        ClearThreadFindHits();
                        return;
                    }
                    _threadFindHits = hits;
                    var index = previous is null ? -1 : Array.IndexOf(hits, previous);
                    if (index < 0)
                        index = Array.FindIndex(hits, hit => hit.TurnId == startTurn &&
                            (startUser is null || (hit.IsUser == startUser && hit.AttachmentIndex == startAttachmentIndex)));
                    if (index < 0)
                    {
                        // If the visible turn doesn't match, start at the first later turn and then wrap.
                        var later = turns.Skip(viewport).Select(turn => turn.TurnId).ToHashSet();
                        index = Array.FindIndex(hits, hit => later.Contains(hit.TurnId));
                    }
                    SetThreadFindIndex(Math.Max(0, index), scroll: previous is null || index < 0 || hits[index] != previous);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                finally
                {
                    if (_threadFindSearch == source)
                    {
                        _threadFindSearch = null;
                        IsThreadFindPending = false;
                        NotifyFindCount();
                    }
                }
            }
        }
    }

    [RelayCommand]
    private void MoveThreadFind(int direction)
    {
        if (HasThreadFindMatches)
            SetThreadFindIndex((_threadFindIndex + direction + _threadFindHits.Length) % _threadFindHits.Length);
    }

    private void SetThreadFindIndex(int index, bool scroll = true)
    {
        _threadFindIndex = index;
        var active = _threadFindHits[index];
        UnmarkFindTurn();
        if (!ActiveTurns.Any(turn => turn.Record.TurnId == active.TurnId))
            LoadEarlierHistory(active.TurnId);
        _markedFindTurn = ActiveTurns.FirstOrDefault(turn => turn.Record.TurnId == active.TurnId);
        FindRevealedWorkTurn = null;
        if (_markedFindTurn is not null)
        {
            _markedFindTurn.IsUserSearchMatch = active.IsUser && active.AttachmentIndex is null;
            _markedFindTurn.MarkAttachmentFindHit(active.AttachmentIndex);
            _markedFindTurn.IsAssistantSearchMatch = !active.IsUser && active.ProgressIndex is null;
            if (active.ProgressIndex is not null && !_markedFindTurn.ShowWorkDetails)
            {
                FindRevealedWorkTurn = active.TurnId;
                _markedFindTurn.IsWorkExpanded = true;
            }
        }

        if (ActiveThreadFindHit != active)
            ActiveThreadFindHit = active;
        else if (scroll)
            OnPropertyChanged(nameof(ActiveThreadFindHit));
        NotifyFindCount();
    }

    private void NotifyFindCount()
    {
        OnPropertyChanged(nameof(ThreadFindCount));
        OnPropertyChanged(nameof(HasThreadFindMatches));
    }

    private void UnmarkFindTurn()
    {
        if (_markedFindTurn is null) return;
        _markedFindTurn.IsUserSearchMatch = _markedFindTurn.IsAssistantSearchMatch = false;
        _markedFindTurn.MarkAttachmentFindHit(null);
        _markedFindTurn = null;
    }

    private void ClearThreadFindHits()
    {
        UnmarkFindTurn();
        _threadFindHits = [];
        _threadFindIndex = 0;
        FindRevealedWorkTurn = null;
        ActiveThreadFindHit = null;
        IsThreadFindPending = false;
        NotifyFindCount();
    }

    [RelayCommand]
    private void CloseThreadFind()
    {
        if (!IsThreadFindOpen) return;
        _threadFindSearch?.Cancel();
        _threadFindSearch = null;
        IsThreadFindOpen = false;
        ThreadFindQuery = "";
        ClearThreadFindHits();
    }
}
