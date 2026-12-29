using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int MaxThreadFindHits = 50_000;
    internal const string SettledFindProjectPropertyName = nameof(CurrentProject);
    internal bool HasLocalSettledFindProject => CurrentProject is { IsRemote: false };
    private CancellationTokenSource? _threadFindSearch;
    private IDisposable? _threadFindLiveRefresh;
    private ChatTurnViewModel? _observedFindLiveTurn;
    private bool _observingFindTimeline;
    private bool _threadFindHasMore;
    private ThreadFindHit[] _threadFindHits = [];
    private int _threadFindIndex;
    private long _threadFindNavigation;
    private ThreadFindAnnouncement? _threadFindAnnouncement;
    private ChatTurnViewModel? _markedFindTurn;
    private long _settledFindMarkGeneration;
    private SettledFindProjection? _settledFindProjection;

    private sealed record SettledFindProjection(ThreadFindHit[] Hits, string ThreadId, long Visit, string Query,
        IReadOnlyDictionary<string, string?> Sources);

    private static bool IsSettledAssistantMarkHit(ThreadFindHit hit) =>
        hit is { IsUser: false, ProgressIndex: null, AttachmentIndex: null, PlanActivityIndex: null,
            NativeSteerIndex: null, PlanItemId: null, IsPlanTitle: false };

    private static IReadOnlyDictionary<string, string?> CaptureSettledFindSources(
        IReadOnlyList<FindTurnSnapshot> turns, IEnumerable<ThreadFindHit> hits, CancellationToken cancellation)
    {
        // At most the existing capped search hits; retain references to exact
        // captured immutable source strings, not additional transcript copies.
        var candidates = hits.Where(IsSettledAssistantMarkHit).Select(hit => hit.TurnId)
            .ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var turn in turns)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!candidates.Contains(turn.TurnId)) continue;
            if (!result.TryAdd(turn.TurnId, turn.SettledFindMarkEligible ? turn.Assistant : null))
                result[turn.TurnId] = null; // duplicate identity is never an exact source receipt
        }
        return result;
    }

    internal event Action? ThreadFindFocusRequested;
    internal string? FindRevealedWorkTurn { get; private set; }
    internal Func<int>? ThreadFindViewportIndex { get; set; }
    internal Func<IReadOnlyList<ThreadFindHit>, string, int?>? ThreadFindViewportOccurrence { get; set; }
    internal bool ReanchoringThreadFindInPlace { get; private set; }

    [ObservableProperty]
    private bool _isThreadFindOpen;

    [ObservableProperty]
    private ThreadFindHit? _activeThreadFindHit;

    [ObservableProperty]
    private string _threadFindQuery = "";

    [ObservableProperty]
    private bool _isThreadFindPending;

    private bool _threadFindFailed;

    private ThreadFindFeedbackKind CurrentThreadFindFeedback => ThreadFindFeedback.Describe(
        IsThreadFindOpen, ThreadFindQuery, IsThreadFindPending, _threadFindFailed, _threadFindHits.Length);

    public bool HasThreadFindMatches => CurrentThreadFindFeedback == ThreadFindFeedbackKind.Matches;
    public bool HasNoThreadFindMatches => CurrentThreadFindFeedback == ThreadFindFeedbackKind.NoResults;
    public bool ThreadFindFailed => CurrentThreadFindFeedback == ThreadFindFeedbackKind.Failed;
    public string ThreadFindHighlightQuery => ThreadFindFeedback.HighlightQuery(
        IsThreadFindOpen, ThreadFindQuery, ActiveThreadFindHit is not null);
    public string ThreadFindCount => CurrentThreadFindFeedback switch
    {
        ThreadFindFeedbackKind.Searching => UiText.T("正在查找…"),
        ThreadFindFeedbackKind.Failed => UiText.T("查找失败"),
        ThreadFindFeedbackKind.NoResults => "0/0",
        ThreadFindFeedbackKind.Matches => $"{_threadFindIndex + 1}/{_threadFindHits.Length}{(_threadFindHasMore ? "+" : "")}",
        _ => "",
    };

    public string ThreadFindAnnouncementText => _threadFindAnnouncement?.Text ?? "";

    private void PublishFindAnnouncement(bool settled, bool provisional = false)
    {
        var previous = ThreadFindAnnouncementText;
        _threadFindAnnouncement = ThreadFindAnnouncement.Next(
            _threadFindAnnouncement, _threadFindNavigation, ThreadFindCount, settled, provisional);
        if (ThreadFindAnnouncementText != previous)
            OnPropertyChanged(nameof(ThreadFindAnnouncementText));
    }

    private void ClearFindAnnouncement()
    {
        var previous = ThreadFindAnnouncementText;
        _threadFindAnnouncement = null;
        if (previous.Length != 0) OnPropertyChanged(nameof(ThreadFindAnnouncementText));
    }

    [RelayCommand]
    private void RetryThreadFind()
    {
        if (ThreadFindFailed) QueueThreadFind();
    }

    [RelayCommand]
    private void OpenThreadFind()
    {
        if (ActiveThread is null) return;
        var reopen = IsThreadFindOpen;
        IsThreadFindOpen = true;
        if (!string.IsNullOrWhiteSpace(ThreadFindQuery))
        {
            if (reopen && HasThreadFindMatches && _threadFindLiveRefresh is null &&
                ThreadFindViewportOccurrence?.Invoke(_threadFindHits, ThreadFindQuery.Trim()) is { } index &&
                (uint)index < (uint)_threadFindHits.Length)
            {
                // Publish the newly active occurrence, but don't scroll away
                // from the exact mounted match the user is looking at.
                _threadFindNavigation++;
                ReanchoringThreadFindInPlace = true;
                try { SetThreadFindIndex(index, scroll: false); }
                finally { ReanchoringThreadFindInPlace = false; }
                PublishFindAnnouncement(settled: true);
            }
            else QueueThreadFind();
        }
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

        ThreadFindQuery = ThreadSearchQuery.FindQueryForMessageMatch(hit.Snippet, query);
        QueueThreadFind(hit.TurnId, hit.IsUser, preferredOccurrence: hit.RankedPlainOccurrence);
        ThreadFindFocusRequested?.Invoke();
    }

    partial void OnThreadFindQueryChanged(string value)
    {
        if (!IsThreadFindOpen) return;
        ClearThreadFindHits();
        QueueThreadFind();
    }

    private void QueueThreadFind(string? startTurn = null, bool? startUser = null, bool preserveSelection = false,
        int? startAttachmentIndex = null, ThreadMessageHit.ExactOccurrence? preferredOccurrence = null)
    {
        if (!IsThreadFindOpen) return;
        var markGeneration = ++_settledFindMarkGeneration;
        _settledFindProjection = null;
        _markedFindTurn?.SetSettledAssistantFindMark(null);
        if (markGeneration != _settledFindMarkGeneration || !IsThreadFindOpen) return;
        var owner = ActiveThread?.ThreadId;
        var markVisit = ComposerDraftVisit;
        _threadFindSearch?.Cancel();
        _threadFindSearch = null;
        var query = ThreadFindQuery.Trim();
        var previous = preserveSelection ? ActiveThreadFindHit : null;
        if (query.Length == 0)
        {
            ClearThreadFindHits();
            ClearFindAnnouncement();
            return;
        }

        ObserveFindLiveTurn();
        var viewportId = ActiveTurns.ElementAtOrDefault(ThreadFindViewportIndex?.Invoke() ?? 0)?.Record.TurnId;
        var turns = EnumerateTimelineHistory().Select(item => Snapshot(item.Record, item.Model)).ToArray();
        if (preferredOccurrence is { } preference &&
            (startUser != true || startAttachmentIndex is not null || startTurn is null ||
             !string.Equals(query, preference.Literal, StringComparison.OrdinalIgnoreCase) ||
             !turns.Any(turn => turn.TurnId == startTurn &&
                 string.Equals(turn.User, preference.PlainSource, StringComparison.Ordinal))))
            preferredOccurrence = null;
        var viewport = Math.Max(0, Array.FindIndex(turns, turn => turn.TurnId == viewportId));
        if (preserveSelection && startTurn is null) startTurn = previous?.TurnId;
        startTurn ??= turns.ElementAtOrDefault(viewport)?.TurnId;
        var source = new CancellationTokenSource();
        _threadFindSearch = source;
        _threadFindFailed = false;
        IsThreadFindPending = true;
        if (!preserveSelection)
        {
            _threadFindNavigation++;
            PublishFindAnnouncement(settled: true, provisional: true);
        }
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
                    var (hits, exactSources) = await Task.Run(() =>
                    {
                        var matches = turns.SelectMany(turn => ThreadFind.TranscriptHits(turn.TurnId, turn.User,
                            turn.Assistant, turn.Progress, turn.Activities, turn.Files, turn.Attachments,
                            turn.NativeSteerInputs, DemoConversation.TranslateMarkdown, query, token,
                            webReferenceLinks: turn.WebReferenceLinks, plainEqualsHeadings: turn.PlainSettledReplyBlocks,
                            plainThematicDividers: turn.PlainSettledReplyBlocks, literalPre: turn.LiteralPre))
                            .Take(MaxThreadFindHits + 1).ToArray();
                        return (matches, CaptureSettledFindSources(turns, matches.Take(MaxThreadFindHits), token));
                    }, token);
                    if (_threadFindSearch != source || !IsThreadFindOpen || ActiveThread?.ThreadId != owner) return;
                    if (hits.Length == 0)
                    {
                        ClearThreadFindHits();
                        return;
                    }
                    _threadFindHasMore = hits.Length > MaxThreadFindHits;
                    if (_threadFindHasMore) hits = hits[..MaxThreadFindHits];
                    _threadFindHits = hits;
                    _settledFindProjection = owner is not null && ComposerDraftVisit == markVisit && ThreadFindQuery.Trim() == query
                        ? new(hits, owner, markVisit, query, exactSources) : null;
                    var index = previous is null ? -1 : Array.FindIndex(hits, hit => hit.MatchesSameVisibleOccurrence(previous));
                    if (index < 0 && preferredOccurrence is { } preferred && ActiveThread?.ImportedConversation is null &&
                        EnumerateTimelineHistory().Any(item => item.Record.TurnId == startTurn && !item.Record.IsInherited &&
                            item.Model?.IsLive != true && item.Record.Execution?.IsAgentWake != true &&
                            string.Equals(item.Record.UserMessage, preferred.PlainSource, StringComparison.Ordinal) &&
                            string.Equals(item.Model?.UserMessage ?? UiText.T(item.Record.UserMessage),
                                preferred.PlainSource, StringComparison.Ordinal)))
                        index = Array.FindIndex(hits, hit => hit.TurnId == startTurn && hit.IsUser &&
                            hit.Offset == preferred.Offset && hit.AttachmentIndex is null && hit.NativeSteerIndex is null &&
                            hit.PlanActivityIndex is null && hit.ProgressIndex is null);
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
                catch (Exception)
                {
                    if (_threadFindSearch != source || !IsThreadFindOpen || ActiveThread?.ThreadId != owner) return;
                    // Do not mistake a failure for an empty result or expose search text in the status.
                    ClearThreadFindHits(failed: true);
                }
                finally
                {
                    if (_threadFindSearch == source)
                    {
                        _threadFindSearch = null;
                        IsThreadFindPending = false;
                        NotifyFindCount();
                        PublishFindAnnouncement(settled: true);
                    }
                }
            }
        }
    }

    // Only the main locally held conversation can opt in. A side or imported
    // transcript keeps its prior text projection. This is display-only.
    public bool SupportsLiteralPreTranscript => !IsImportedPreview && !IsViewingNativeAgent &&
        ActiveThread is { LocalSideChatParentId: null, ImportedConversation: null };

    private sealed record FindTurnSnapshot(string TurnId, string User, string Assistant,
        IReadOnlyList<TurnProgressMessage> Progress, IReadOnlyList<TurnActivityItem> Activities,
        IReadOnlyList<InlineFileReference> Files, IReadOnlyList<MessageAttachment> Attachments,
        IReadOnlyList<string> NativeSteerInputs, bool WebReferenceLinks, bool PlainSettledReplyBlocks, bool LiteralPre,
        bool SettledFindMarkEligible);

    private FindTurnSnapshot Snapshot(ChatTurnRecord record, ChatTurnViewModel? model)
    {
        var wake = record.Execution?.IsAgentWake == true;
        var live = model?.IsLive == true;
        var assistant = live ? model!.PresentedStreamingText : model?.AssistantMessage ??
            DemoConversation.TranslateMarkdown(record.WorkLog?.FinalMarkdown ?? record.AssistantMarkdown);
        var literalPre = SupportsLiteralPreTranscript && !live && model?.IsReadOnlyConversation != true &&
            PlainPreTranscript.HasExactRecordSource(record, assistant) &&
            (model is null || model.HasFinalReply && model.AssistantDisplayMarkdown == assistant);
        var settledFindMarkEligible = SupportsLiteralPreTranscript && CurrentProject is { IsRemote: false } &&
            !live && !record.IsInherited && model?.IsReadOnlyConversation != true &&
            record.Execution is not { Status: not ThreadStatus.Completed } &&
            assistant.Length is > 0 and <= 4096 && !assistant.Contains('\n') && !assistant.Contains('\r') &&
            (model is null || model.HasFinalReply && model.AssistantDisplayMarkdown == assistant);
        return new(record.TurnId,
            wake ? "" : model?.UserMessage ?? UiText.T(record.UserMessage),
            assistant,
            live ? model!.ProgressMessages.ToArray() : record.WorkLog?.ProgressMessages ?? [],
            live ? model!.VisibleActivities.Select(activity => activity.Item).ToArray() : record.Activities,
            record.ReferencedFiles,
            wake ? [] : model?.SentAttachmentRecords ?? SentAttachmentPresentation.DisplayedRecords(record.Attachments),
            model?.NativeSteerInputs ?? record.Execution?.SteerTexts() ?? [],
            !live && ChatTurnViewModel.HasReferenceLinkSource(record), !live && ChatTurnViewModel.HasReferenceLinkSource(record), literalPre,
            settledFindMarkEligible);
    }

    private void ObserveFindLiveTurn()
    {
        if (!_observingFindTimeline)
        {
            ActiveTurns.CollectionChanged += OnFindTimelineChanged;
            _observingFindTimeline = true;
        }
        var next = ActiveTurns.LastOrDefault(turn => turn.IsLive);
        if (next == _observedFindLiveTurn) return;
        if (_observedFindLiveTurn is not null) _observedFindLiveTurn.PropertyChanged -= OnFindLiveChanged;
        _observedFindLiveTurn = next;
        if (next is not null) next.PropertyChanged += OnFindLiveChanged;
    }

    private void OnFindTimelineChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        // An unanswered live prompt can be added without replacing the thread's persisted turn list.
        if (args.NewItems?.OfType<ChatTurnViewModel>().Any(turn => turn.IsLive && turn != _observedFindLiveTurn) == true)
            ScheduleFindLiveRefresh();
    }

    private void OnFindLiveChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(ChatTurnViewModel.PresentedStreamingText) or nameof(ChatTurnViewModel.PresentedWorkRows) or
            nameof(ChatTurnViewModel.HasNativeSteerInputs) or nameof(ChatTurnViewModel.IsLive))) return;
        ScheduleFindLiveRefresh();
    }

    private void ScheduleFindLiveRefresh()
    {
        if (_threadFindLiveRefresh is not null) return;
        // Throttle rather than resetting debounce on every streamed token.
        _threadFindLiveRefresh = DispatcherTimer.RunOnce(() =>
        {
            _threadFindLiveRefresh = null;
            QueueThreadFind(preserveSelection: true);
        }, TimeSpan.FromMilliseconds(350));
    }

    [RelayCommand]
    private void MoveThreadFind(int direction)
    {
        if (!HasThreadFindMatches) return;
        _threadFindNavigation++;
        SetThreadFindIndex(ThreadFindFeedback.Step(_threadFindIndex, _threadFindHits.Length, direction));
        PublishFindAnnouncement(settled: true);
    }

    private void SetThreadFindIndex(int index, bool scroll = true)
    {
        var markGeneration = ++_settledFindMarkGeneration;
        var markProjection = _settledFindProjection;
        var selectedHits = _threadFindHits;
        _markedFindTurn?.SetSettledAssistantFindMark(null);
        if (markGeneration != _settledFindMarkGeneration || !ReferenceEquals(selectedHits, _threadFindHits)) return;
        _threadFindIndex = index;
        var active = selectedHits[index];
        var keepsWorkOpen = _markedFindTurn?.Record.TurnId == active.TurnId &&
            (active.ProgressIndex is not null || active.PlanActivityIndex is not null);
        var keepsUserMessageOpen = _markedFindTurn?.Record.TurnId == active.TurnId &&
            active.IsUser && active.AttachmentIndex is null && active.NativeSteerIndex is null;
        var formerWork = keepsWorkOpen ? _markedFindTurn : null;
        var formerUserMessage = keepsUserMessageOpen ? _markedFindTurn : null;
        UnmarkFindTurn(keepWorkOpen: keepsWorkOpen, keepUserMessageOpen: keepsUserMessageOpen);
        if (!ActiveTurns.Any(turn => turn.Record.TurnId == active.TurnId))
            LoadEarlierHistory(active.TurnId);
        _markedFindTurn = ActiveTurns.FirstOrDefault(turn => turn.Record.TurnId == active.TurnId);
        FindRevealedWorkTurn = null;
        if (formerWork != _markedFindTurn) formerWork?.SetFindWorkRevealed(false);
        if (formerUserMessage != _markedFindTurn) formerUserMessage?.SetFindUserMessageRevealed(false);
        if (_markedFindTurn is not null)
        {
            _markedFindTurn.IsUserSearchMatch = active.IsUser && active.AttachmentIndex is null && active.NativeSteerIndex is null;
            // A sender preview has no visible text layout until opened. Reveal it
            // before measuring the occurrence, without changing manual expansion.
            if (_markedFindTurn.IsUserSearchMatch && _markedFindTurn.HasThreadSender)
                _markedFindTurn.SetFindUserMessageRevealed(true);
            _markedFindTurn.MarkAttachmentFindHit(active.AttachmentIndex);
            _markedFindTurn.IsAssistantSearchMatch = !active.IsUser && active.ProgressIndex is null && active.PlanActivityIndex is null;
            if (active.ProgressIndex is not null || active.PlanActivityIndex is not null)
            {
                if (!_markedFindTurn.ShowWorkDetails)
                {
                    FindRevealedWorkTurn = active.TurnId;
                    _markedFindTurn.SetFindWorkRevealed(true);
                }
            }
        }

        if (ActiveThreadFindHit != active)
            ActiveThreadFindHit = active;
        else if (scroll)
            OnPropertyChanged(nameof(ActiveThreadFindHit));
        NotifyFindCount();

        // Synchronous bindings/observers may close Find, move its selection,
        // leave and revisit the route, or replace the source before publishing.
        // A marker is derived only from this precise accepted search result.
        if (markGeneration != _settledFindMarkGeneration || !ReferenceEquals(markProjection, _settledFindProjection) ||
            markProjection is null || !ReferenceEquals(markProjection.Hits, _threadFindHits) ||
            _threadFindIndex != index || !IsThreadFindOpen || ActiveThreadFindHit != active ||
            ActiveThread?.ThreadId != markProjection.ThreadId || ComposerDraftVisit != markProjection.Visit ||
            ThreadFindQuery.Trim() != markProjection.Query || markProjection.Query.Length == 0 ||
            !SupportsLiteralPreTranscript || CurrentProject is not { IsRemote: false } ||
            !IsSettledAssistantMarkHit(active) ||
            _markedFindTurn is not { IsLive: false, IsReadOnlyConversation: false } owner ||
            owner.Record.TurnId != active.TurnId || owner.Record.IsInherited ||
            owner.Record.Execution is { Status: not ThreadStatus.Completed } ||
            !ActiveTurns.Any(turn => ReferenceEquals(turn, owner)) ||
            !markProjection.Sources.TryGetValue(active.TurnId, out var literal) || literal is null ||
            owner.AssistantMessage != literal || owner.AssistantDisplayMarkdown != literal) return;
        owner.SetSettledAssistantFindMark(new(owner, markProjection.ThreadId, markProjection.Visit,
            literal, markProjection.Query, active));
    }

    private void NotifyFindCount()
    {
        OnPropertyChanged(nameof(ThreadFindCount));
        OnPropertyChanged(nameof(HasThreadFindMatches));
        OnPropertyChanged(nameof(HasNoThreadFindMatches));
        OnPropertyChanged(nameof(ThreadFindFailed));
        OnPropertyChanged(nameof(ThreadFindHighlightQuery));
    }

    private void UnmarkFindTurn(bool keepWorkOpen = false, bool keepUserMessageOpen = false)
    {
        if (_markedFindTurn is null) return;
        _markedFindTurn.IsUserSearchMatch = _markedFindTurn.IsAssistantSearchMatch = false;
        _markedFindTurn.MarkAttachmentFindHit(null);
        if (!keepWorkOpen) _markedFindTurn.SetFindWorkRevealed(false);
        if (!keepUserMessageOpen) _markedFindTurn.SetFindUserMessageRevealed(false);
        _markedFindTurn = null;
    }

    private void ClearThreadFindHits(bool failed = false)
    {
        var markGeneration = ++_settledFindMarkGeneration;
        _settledFindProjection = null;
        _markedFindTurn?.SetSettledAssistantFindMark(null);
        if (markGeneration != _settledFindMarkGeneration) return;
        UnmarkFindTurn();
        _threadFindHits = [];
        _threadFindHasMore = false;
        _threadFindFailed = failed;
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
        _threadFindLiveRefresh?.Dispose();
        _threadFindLiveRefresh = null;
        if (_observedFindLiveTurn is not null) _observedFindLiveTurn.PropertyChanged -= OnFindLiveChanged;
        _observedFindLiveTurn = null;
        if (_observingFindTimeline) ActiveTurns.CollectionChanged -= OnFindTimelineChanged;
        _observingFindTimeline = false;
        IsThreadFindOpen = false;
        ThreadFindQuery = "";
        ClearThreadFindHits();
        ClearFindAnnouncement();
    }
}
