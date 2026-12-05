using System.Data.Common;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly Dictionary<string, TurnReplyReference> _replyDrafts = new(StringComparer.Ordinal);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReplyDraft))]
    private TurnReplyReference? _replyDraft;

    public bool HasReplyDraft => ReplyDraft is not null;
    internal event Action<string>? AssistantMessageRequested;
    internal event Action<string, string>? ActivityReplySourceRequested;

    private const string MissingReplySourceFeedback = "找不到被引用的回复。";
    private const string MissingActivityReplySourceFeedback = "找不到被引用的工具步骤。";
    private const string ResponseCopyFailedFeedback = "无法复制消息，请重试。";

    internal void ReportResponseCopyResult(bool successful)
    {
        var message = UiText.T(ResponseCopyFailedFeedback);
        if (!successful) AttachmentFeedback = message;
        else if (AttachmentFeedback == message) AttachmentFeedback = "";
    }

    internal bool BeginReply(ChatTurnViewModel turn)
    {
        if (ActiveThread is not { } thread || !CanWriteMainConversation || HasProviderQuestion || PendingAction?.IsQuestion == true ||
            !ActiveTurns.Contains(turn) || CreateComposerReplyReference(thread.ThreadId, turn) is not { } reply) return false;

        ReplyDraft = reply;
        return true;
    }

    internal bool CanBeginActivityReply(ChatTurnViewModel turn, TurnActivityViewModel activity) =>
        ActiveThread is not null && CanWriteMainConversation && !HasProviderQuestion && !HasPendingPreviewAction &&
        !IsOverlayOpen && !IsModelPickerOpen && !turn.IsLive && !turn.IsReadOnlyConversation && ActiveTurns.Contains(turn) &&
        turn.VisibleActivities.Contains(activity) && ToolStepCitation.CanCite(activity.Item.Kind);

    internal bool BeginActivityReply(ChatTurnViewModel turn, TurnActivityViewModel activity)
    {
        if (!CanBeginActivityReply(turn, activity) || ActiveThread is not { } thread ||
            ToolStepCitation.Create(thread.ThreadId, turn.Record, activity.Item.Id) is not { } reply)
            return false;

        ReplyDraft = reply; // Existing text and attachments are not changed or submitted.
        if (AttachmentFeedback == UiText.T(MissingActivityReplySourceFeedback)) AttachmentFeedback = "";
        return true;
    }

    internal bool BeginEditingPastPrompt(ChatTurnViewModel turn)
    {
        if (ActiveThread is not { } thread || !CanWriteMainConversation || HasProviderQuestion || IsOverlayOpen || IsModelPickerOpen ||
            HasPendingPreviewAction || _composerImports > 0 || _creatingThread || _savingComposerQueue ||
            turn.IsLive || !ActiveTurns.Contains(turn) || !ComposerPromptHistory.CanRecall(turn.Record))
            return false;

        if (ComposerText.Length > 0 || Attachments.Count > 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("输入框已有草稿；提交或暂存后再回填旧提示词。");
            return false;
        }

        try
        {
            // The insert is conditional even if another instance wrote a draft
            // after this composer was loaded. Never replace an existing row.
            if (PersistentEngine is { } store && !store.TryInsertRecalledComposerText(thread.ThreadId, turn.Record.UserMessage))
            {
                AttachmentFeedback = UiText.T("未回填旧提示词：请检查当前会话或已保存草稿。");
                return false;
            }

            _composerTextDraftRetries.Remove(thread.ThreadId);
            SetComposerDraftFields(turn.Record.UserMessage, null, persist: false);
            AttachmentFeedback = "";
            DismissComposerSuggestions();
            return true;
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("未回填旧提示词：请检查当前会话或已保存草稿。");
            return false;
        }
    }

    internal bool CanForkForPromptEdit(ChatTurnViewModel turn) =>
        PersistentEngine is not null && ActiveThread is not null && CanWriteMainConversation && !HasProviderQuestion && !IsOverlayOpen &&
        !IsModelPickerOpen && !HasPendingPreviewAction && !_creatingThread && !_savingComposerQueue &&
        !turn.IsLive && ActiveTurns.Contains(turn) && ComposerPromptHistory.CanRecall(turn.Record);

    internal bool ForkForPromptEdit(ChatTurnViewModel turn, string originalThreadId)
    {
        if (!CanForkForPromptEdit(turn) || ActiveThread is not { } source || source.ThreadId != originalThreadId ||
            PersistentEngine is not { } store || IsOrchestrationClosing)
            return false;

        try
        {
            var title = string.Format(UiText.T("{0} 的分叉"), source.Title);
            if (store.TryCreateComposerEditFork(source.ThreadId, turn.Record.TurnId, turn.Record.UserMessage, title) is not { } fork)
            {
                AttachmentFeedback = UiText.T("无法创建编辑分叉：原消息已变更或不可用。");
                return false;
            }

            // Deliberately do not copy the source's worktree/branch UI state.
            // Selecting the new thread restores its atomically saved unsent draft.
            Threads.Insert(0, fork);
            SelectThread(fork);
            return ActiveThread?.ThreadId == fork.ThreadId;
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("无法创建编辑分叉：请重试。");
            return false;
        }
    }

    private static TurnReplyReference? CreateComposerReplyReference(string threadId, ChatTurnViewModel turn)
    {
        if (!turn.HasFinalReply) return null;

        var opening = ThreadFind.VisibleMarkdown(turn.AssistantMessage, turn.Record.ReferencedFiles).Trim();
        if (opening.Length == 0) opening = turn.AssistantMessage.Trim();
        const int maxExcerpt = 800;
        if (opening.Length > maxExcerpt)
        {
            var end = 0;
            while (end < maxExcerpt)
            {
                var length = StringInfo.GetNextTextElementLength(opening.AsSpan(end));
                if (end + length > maxExcerpt) break;
                end += length;
            }
            opening = opening[..end].TrimEnd() + "…";
        }
        return new(threadId, turn.Record.TurnId, opening);
    }

    private static TurnReplyReference? RestoreComposerReplyReference(ThreadRecord thread, string? sourceKey)
    {
        if (!ToolStepCitation.TryGetStorageSource(sourceKey, out var turnId, out var activityId) ||
            thread.Turns.FirstOrDefault(turn => turn.TurnId == turnId) is not { } origin) return null;
        return activityId is null ? CreateComposerReplyReference(thread.ThreadId, new ChatTurnViewModel(origin))
            : ToolStepCitation.Create(thread.ThreadId, origin, activityId);
    }

    private bool ValidateActivityReplyForSend(string? threadId, TurnReplyReference? reply)
    {
        if (reply?.ActivityId is not { } activityId) return true;
        if (threadId == reply.ThreadId)
        {
            try
            {
                var owner = PersistentEngine is { } store ? store.GetThread(reply.ThreadId)
                    : Threads.FirstOrDefault(thread => thread.ThreadId == reply.ThreadId);
                if (owner?.Turns.FirstOrDefault(turn => turn.TurnId == reply.TurnId) is { } origin &&
                    ToolStepCitation.Create(reply.ThreadId, origin, activityId) == reply)
                    return true;
            }
            catch (DbException) { }
        }
        if (ActiveThread?.ThreadId == threadId) AttachmentFeedback = UiText.T(MissingActivityReplySourceFeedback);
        return false;
    }

    private void OpenActivityReplySource(TurnReplyReference reply, string activityId)
    {
        if (ActiveThread is not { } owner || owner.ThreadId != reply.ThreadId)
        {
            AttachmentFeedback = UiText.T(MissingActivityReplySourceFeedback);
            return;
        }
        try
        {
            var source = PersistentEngine is { } store ? store.GetThread(owner.ThreadId) : owner;
            if (source?.Turns.FirstOrDefault(turn => turn.TurnId == reply.TurnId) is not { } origin ||
                ToolStepCitation.Create(owner.ThreadId, origin, activityId) is null)
            {
                AttachmentFeedback = UiText.T(MissingActivityReplySourceFeedback);
                return;
            }

            bool SourceIsVisible() => ActiveTurns.Any(turn => turn.Record.TurnId == reply.TurnId &&
                turn.VisibleActivities.Count(row => row.Item.Id == activityId && ToolStepCitation.CanCite(row.Item.Kind)) == 1);
            if (!SourceIsVisible()) LoadEarlierHistory(reply.TurnId);
            if (ActiveThread?.ThreadId != owner.ThreadId || !SourceIsVisible())
            {
                AttachmentFeedback = UiText.T(MissingActivityReplySourceFeedback);
                return;
            }

            if (AttachmentFeedback == UiText.T(MissingActivityReplySourceFeedback)) AttachmentFeedback = "";
            ActivityReplySourceRequested?.Invoke(reply.TurnId, activityId);
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T(MissingActivityReplySourceFeedback);
        }
    }

    [RelayCommand]
    private void CancelReply() => ReplyDraft = null;

    [RelayCommand]
    private void OpenReplySource(TurnReplyReference? reply)
    {
        if (reply is null) return;
        if (reply.ActivityId is { } activityId)
        {
            OpenActivityReplySource(reply, activityId);
            return;
        }
        if (Threads.FirstOrDefault(thread => thread.ThreadId == reply.ThreadId) is not { } source ||
            !source.Turns.Any(turn => turn.TurnId == reply.TurnId &&
                !string.IsNullOrWhiteSpace(turn.WorkLog?.FinalMarkdown ?? turn.AssistantMarkdown)))
        {
            // Do not select a different conversation and swap the current
            // composer draft merely to discover that its source was removed.
            AttachmentFeedback = UiText.T(MissingReplySourceFeedback);
            return;
        }

        if (ActiveThread?.ThreadId != source.ThreadId) SelectThread(source);
        bool SourceIsVisible() => ActiveTurns.Any(turn => turn.Record.TurnId == reply.TurnId && turn.HasFinalReply);
        if (!SourceIsVisible()) LoadEarlierHistory(reply.TurnId);
        if (ActiveThread?.ThreadId != source.ThreadId || !SourceIsVisible())
        {
            AttachmentFeedback = UiText.T(MissingReplySourceFeedback);
            return;
        }

        if (AttachmentFeedback == UiText.T(MissingReplySourceFeedback)) AttachmentFeedback = "";
        AssistantMessageRequested?.Invoke(reply.TurnId);
    }

    internal void ForkFromResponse(ChatTurnViewModel turn)
    {
        if (!CanWriteMainConversation || HasProviderQuestion || ActiveThread is not { } source || !ActiveTurns.Contains(turn) || !turn.CanForkResponse) return;

        try
        {
            var fork = _engine.ForkThread(source, turn.Record.TurnId,
                string.Format(UiText.T("{0} 的分叉"), source.Title));
            if (_threadUiStates.TryGetValue(source.ThreadId, out var state))
                _threadUiStates[fork.ThreadId] = new ThreadUiState(false, false, false, null, true, null, state.Branch, state.WorktreePath);
            Threads.Insert(0, fork);
            PersistThreadOrder();
            SelectThread(fork);
        }
        catch (Exception ex)
        {
            ToolName = UiText.T("从这条消息分叉");
            ToolDescription = ex.Message;
            Overlay = WorkspaceOverlay.Tool;
        }
    }
}
