using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int CitationCommentLimit = 2000;
    private const string CitationCommentConflict = "批注未保存，来源或当前草稿已变更。";

    private sealed record CitationCommentDraft(SqliteOrchestrationEngine Store, string ThreadId, string ProjectId,
        long Visit, string TurnId, string Assistant, string? Final, AssistantQuoteLink Citation, string Marker,
        string Original, TurnReplyReference? Reply, IReadOnlyList<ComposerAttachment> Files, ComposerDraftWriteGuard Guard, int? InsertionOffset = null);

    private CitationCommentDraft? _citationComment;
    [ObservableProperty] private string _citationCommentText = "";
    [ObservableProperty] private bool _isCitationCommentOpen;

    public string CitationCommentQuote => _citationComment?.Citation.Selector.Text ?? "";
    private long _citationCommentLengthExcess;
    // This is only a passive length hint, not a claim that the draft is
    // still writable or that a provider turn could be started.
    public bool IsCitationCommentWithinLength => _citationCommentLengthExcess == 0;
    public string CitationCommentLengthFeedback => IsCitationCommentWithinLength ? "" :
        TimelineWorkText.Format("批注后的草稿超出 {0} 个字符（上限 {1}）。请缩短批注或草稿。",
            _citationCommentLengthExcess, ComposerSubmissionValidator.ProviderTurnLimit);

    partial void OnCitationCommentTextChanged(string value) => UpdateCitationCommentLengthFeedback();

    private void UpdateCitationCommentLengthFeedback()
    {
        long excess = 0;
        if (!_applyingComposerHistory && !IsBrowsingComposerHistory &&
            _citationComment is { } pending && pending.Visit == _composerDraftVisit &&
            ActiveThread?.ThreadId == pending.ThreadId && ReferenceEquals(PersistentEngine, pending.Store) &&
            ComposerText == pending.Original && ReplyDraft == pending.Reply && Attachments.SequenceEqual(pending.Files) &&
            CitationCommentText.Trim() is { Length: > 0 and <= CitationCommentLimit } comment &&
            pending.Original.Length <= 2 * ComposerSubmissionValidator.ProviderTurnLimit)
        {
            // Bound per-keystroke work to ordinary-sized retained drafts.
            // Unknown/stale/exceptional oversized captures keep the existing
            // actual Save validation and conflict path instead of guessing.
            var (body, _) = BuildCitationCommentBody(pending, comment);
            excess = ComposerSubmissionValidator.ValidateProviderTurn(body, pending.Reply).ExcessCharacters;
        }
        if (_citationCommentLengthExcess == excess) return;
        _citationCommentLengthExcess = excess;
        OnPropertyChanged(nameof(IsCitationCommentWithinLength));
        if (_citationCommentLengthExcess == excess)
            OnPropertyChanged(nameof(CitationCommentLengthFeedback));
    }

    private bool CanOwnCitationComment(string threadId, string projectId, long visit, bool ownDispatch = false) =>
        visit == _composerDraftVisit && !IsStaticPreview && !IsImportedPreview && !IsScheduledWorker &&
        !IsViewingNativeAgent && !IsOrchestrationClosing && CanWriteMainConversation &&
        !HasProviderQuestion && !HasPendingPreviewAction && !IsBrowsingComposerHistory && !IsEditingQueuedPrompt &&
        (ownDispatch || !IsSavingCurrentComposerQueue) && !ComposerImportInProgress() &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == projectId &&
        ActiveThread is { LocalSideChatParentId: null } thread && thread.ThreadId == threadId &&
        thread.ProjectId == projectId && !_archivedThreads.Contains(threadId);

    internal bool TryOpenCitationComment(ChatTurnViewModel turn, AssistantQuoteLink citation, string visibleSelectionBlock)
    {
        if (LoadedQuoteThread(turn) is not { } thread || PersistentEngine is not { } store ||
            !CanOwnCitationComment(thread.ThreadId, thread.ProjectId, _composerDraftVisit) ||
            citation.LocateLocal(thread.ThreadId, turn.Record.TurnId, visibleSelectionBlock) is null ||
            citation.Serialize() is not { } marker) return false;

        var record = turn.Record;
        if (_citationComment is { } current && current.ThreadId == thread.ThreadId && current.Visit == _composerDraftVisit)
            return current.Citation == citation && current.TurnId == record.TurnId && IsCitationCommentOpen;
        try
        {
            var visit = _composerDraftVisit;
            FlushComposerTextDraft();
            if (!CanOwnCitationComment(thread.ThreadId, thread.ProjectId, visit) ||
                _composerTextDraftRetries.ContainsKey(thread.ThreadId)) return false;
            var original = ComposerText;
            var reply = ReplyDraft;
            var attachments = Attachments.ToArray();
            var guard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
            if ((guard.Body ?? "") != original ||
                guard.ReplyTurnId != (reply is null ? null : ToolStepCitation.StorageKey(reply)) ||
                !(store.ReadFullComposerDraftState(thread.ThreadId)?.Attachments ?? []).SequenceEqual(CachedDraftAttachments()) ||
                CachedDraftAttachments().Length != attachments.Length) return false;
            var persisted = store.GetThread(thread.ThreadId);
            if (persisted is not { LocalSideChatParentId: null } || persisted.ProjectId != thread.ProjectId ||
                !persisted.Turns.Any(item => item.TurnId == record.TurnId &&
                    (item.AssistantMarkdown ?? "") == (record.AssistantMarkdown ?? "") &&
                    item.WorkLog?.FinalMarkdown == record.WorkLog?.FinalMarkdown)) return false;
            _citationComment = new(store, thread.ThreadId, thread.ProjectId, visit, record.TurnId,
                record.AssistantMarkdown ?? "", record.WorkLog?.FinalMarkdown, citation, marker, original, reply, attachments, guard);
            CitationCommentText = "";
            UpdateCitationCommentLengthFeedback();
            OnPropertyChanged(nameof(CitationCommentQuote));
            IsCitationCommentOpen = true;
            return true;
        }
        catch (Exception error) when (error is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AttachmentFeedback = UiText.T(CitationCommentConflict);
            return false;
        }
    }

    [RelayCommand]
    private void CancelCitationComment()
    {
        if (_citationComment is null && !IsCitationCommentOpen) return;
        _citationComment = null;
        IsCitationCommentOpen = false;
        CitationCommentText = "";
        UpdateCitationCommentLengthFeedback();
        OnPropertyChanged(nameof(CitationCommentQuote));
    }

    // This shortcut may only submit the ordinary draft that already holds
    // the precise copied marker. It never appends an empty annotation.
    internal Task SendFromEmptyCitationCommentAsync(Action onAccepted) =>
        _citationComment is { } pending && CanDispatchOwnedCitationDraft(pending, ownDispatch: false)
            ? SendPromptCore(null, pending, onAccepted) : Task.CompletedTask;

    private bool CanDispatchOwnedCitationDraft(CitationCommentDraft pending, bool ownDispatch)
    {
        if (!ReferenceEquals(_citationComment, pending) || !IsCitationCommentOpen || CitationCommentText.Length != 0 ||
            !CanOwnCitationComment(pending.ThreadId, pending.ProjectId, pending.Visit, ownDispatch) ||
            !ReferenceEquals(PersistentEngine, pending.Store) ||
            IsActiveThreadRunning || IsActiveThreadStopping || _liveRuns.ContainsKey(pending.ThreadId) ||
            _hostLifetime.IsCancellationRequested || IsOverlayOpen || IsModelPickerOpen ||
            IsRecordingVoice || HasFreshComposerContext || PendingAction is not null ||
            ComposerText != pending.Original || ReplyDraft is not null || pending.Reply is not null ||
            Attachments.Count != 0 || pending.Files.Count != 0)
            return false;

        var original = pending.Original;
        var marker = original.IndexOf(pending.Marker, StringComparison.Ordinal);
        if (marker < 0 || AssistantQuoteLink.Parse(pending.Marker) != pending.Citation ||
            original.IndexOf(pending.Marker, marker + pending.Marker.Length, StringComparison.Ordinal) >= 0 ||
            original.AsSpan().IndexOfAny("\r\n`".AsSpan()) >= 0 ||
            original.StartsWith("    ", StringComparison.Ordinal) || original.StartsWith('\t') ||
            original.TrimStart().StartsWith('>') || original.TrimStart().StartsWith('/') ||
            (marker > 0 && !char.IsWhiteSpace(original[marker - 1])) ||
            ComposerTriggerDetection.TryParseSideChat(original, out _))
            return false;

        try
        {
            var thread = pending.Store.GetThread(pending.ThreadId);
            return thread is { LocalSideChatParentId: null } && thread.ProjectId == pending.ProjectId &&
                pending.Store.ReadComposerDraftWriteGuard(pending.ThreadId) == pending.Guard &&
                thread.Turns.Any(turn => turn.TurnId == pending.TurnId &&
                    (turn.AssistantMarkdown ?? "") == pending.Assistant && turn.WorkLog?.FinalMarkdown == pending.Final);
        }
        catch (Exception error) when (error is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Consume exactly the captured durable draft, never a freshly read peer
    // revision. The ordinary admission then clears only its local editor state.
    private bool TryConsumeOwnedCitationDraft(CitationCommentDraft pending)
    {
        if (!CanDispatchOwnedCitationDraft(pending, ownDispatch: true)) return false;
        try { return pending.Store.TryConsumeLocalComposerDraft(pending.ProjectId, pending.ThreadId, pending.Guard); }
        catch (Exception error) when (error is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        { return false; }
    }

    internal void CaptureCitationCommentInsertion(string editorText, int caret)
    {
        if (_citationComment is not { InsertionOffset: null } pending ||
            editorText != pending.Original || editorText != ComposerText || caret <= 0 || caret >= editorText.Length ||
            !char.IsWhiteSpace(editorText[caret]) || char.IsWhiteSpace(editorText[caret - 1]) ||
            editorText.AsSpan().IndexOfAny("\r\n`[]<>".AsSpan()) >= 0 ||
            !CanOwnCitationComment(pending.ThreadId, pending.ProjectId, pending.Visit))
            return;
        _citationComment = pending with { InsertionOffset = caret };
        UpdateCitationCommentLengthFeedback();
    }

    // The actual local draft save and passive length preview use the same
    // literal annotation and existing insertion offset arithmetic.
    private static (string Body, int? Caret) BuildCitationCommentBody(CitationCommentDraft pending, string comment)
    {
        var annotation = pending.Marker + "\n" + comment;
        var insertionPrefix = pending.InsertionOffset is int at
            ? pending.Original[..at] + "\n\n" + annotation + "\n\n" : null;
        var body = insertionPrefix is null
            ? (pending.Original.Length == 0 ? "" : pending.Original + "\n\n") + annotation
            : insertionPrefix + pending.Original[pending.InsertionOffset!.Value..];
        return (body, insertionPrefix?.Length);
    }

    [RelayCommand]
    private void SaveCitationComment() => SaveOwnedCitationComment();

    // The caller receives a caret only after the owned draft was updated.
    internal int? SaveOwnedCitationComment()
    {
        if (_citationComment is not { } pending || CitationCommentText.Trim() is not { Length: > 0 and <= CitationCommentLimit } comment)
            return null;
        if (!CanOwnCitationComment(pending.ThreadId, pending.ProjectId, pending.Visit) ||
            !ReferenceEquals(PersistentEngine, pending.Store)) { CancelCitationComment(); return null; }

        try
        {
            var current = pending.Store.GetThread(pending.ThreadId);
            var sourceStillOwns = current is { LocalSideChatParentId: null } && current.ProjectId == pending.ProjectId &&
                current.Turns.Any(item => item.TurnId == pending.TurnId && (item.AssistantMarkdown ?? "") == pending.Assistant &&
                    item.WorkLog?.FinalMarkdown == pending.Final);
            var (body, caret) = BuildCitationCommentBody(pending, comment);
            if (!sourceStillOwns || ComposerText != pending.Original || ReplyDraft != pending.Reply ||
                !Attachments.SequenceEqual(pending.Files) || !ComposerSubmissionValidator.ValidateProviderTurn(body, pending.Reply).CanDispatch ||
                !pending.Store.TryReplaceComposerDraftBody(pending.ThreadId, pending.Guard, body))
            {
                AttachmentFeedback = UiText.T(CitationCommentConflict);
                return null;
            }
            CancelCitationComment();
            if (AttachmentFeedback == UiText.T(CitationCommentConflict)) AttachmentFeedback = "";
            SetComposerDraftFields(body, pending.Reply, persist: false);
            return caret;
        }
        catch (Exception error) when (error is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AttachmentFeedback = UiText.T(CitationCommentConflict);
            return null;
        }
    }
}
