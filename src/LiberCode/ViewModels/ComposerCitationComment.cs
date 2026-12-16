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
        string Original, TurnReplyReference? Reply, IReadOnlyList<ComposerAttachment> Files, ComposerDraftWriteGuard Guard);

    private CitationCommentDraft? _citationComment;
    [ObservableProperty] private string _citationCommentText = "";
    [ObservableProperty] private bool _isCitationCommentOpen;

    public string CitationCommentQuote => _citationComment?.Citation.Selector.Text ?? "";

    private bool CanOwnCitationComment(string threadId, string projectId, long visit) =>
        visit == _composerDraftVisit && !IsStaticPreview && !IsImportedPreview && !IsScheduledWorker &&
        !IsViewingNativeAgent && !IsOrchestrationClosing && CanWriteMainConversation &&
        !HasProviderQuestion && !HasPendingPreviewAction && !IsBrowsingComposerHistory && !IsEditingQueuedPrompt &&
        !IsSavingCurrentComposerQueue && !ComposerImportInProgress() &&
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
        OnPropertyChanged(nameof(CitationCommentQuote));
    }

    [RelayCommand]
    private void SaveCitationComment()
    {
        if (_citationComment is not { } pending || CitationCommentText.Trim() is not { Length: > 0 and <= CitationCommentLimit } comment)
            return;
        if (!CanOwnCitationComment(pending.ThreadId, pending.ProjectId, pending.Visit) ||
            !ReferenceEquals(PersistentEngine, pending.Store)) { CancelCitationComment(); return; }

        try
        {
            var current = pending.Store.GetThread(pending.ThreadId);
            var sourceStillOwns = current is { LocalSideChatParentId: null } && current.ProjectId == pending.ProjectId &&
                current.Turns.Any(item => item.TurnId == pending.TurnId && (item.AssistantMarkdown ?? "") == pending.Assistant &&
                    item.WorkLog?.FinalMarkdown == pending.Final);
            var body = (pending.Original.Length == 0 ? "" : pending.Original + "\n\n") + pending.Marker + "\n" + comment;
            if (!sourceStillOwns || ComposerText != pending.Original || ReplyDraft != pending.Reply ||
                !Attachments.SequenceEqual(pending.Files) || !ComposerSubmissionValidator.ValidateProviderTurn(body, pending.Reply).CanDispatch ||
                !pending.Store.TryReplaceComposerDraftBody(pending.ThreadId, pending.Guard, body))
            {
                AttachmentFeedback = UiText.T(CitationCommentConflict);
                return;
            }
            CancelCitationComment();
            if (AttachmentFeedback == UiText.T(CitationCommentConflict)) AttachmentFeedback = "";
            SetComposerDraftFields(body, pending.Reply, persist: false);
        }
        catch (Exception error) when (error is DbException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AttachmentFeedback = UiText.T(CitationCommentConflict);
        }
    }
}
