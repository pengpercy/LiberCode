using System.Data.Common;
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

    internal ThreadRecord? LoadedQuoteThread(ChatTurnViewModel turn)
    {
        if (IsStaticPreview || IsOrchestrationClosing || !CanWriteMainConversation || IsViewingNativeAgent ||
            ActiveThread is not { LocalSideChatParentId: null } current || !ActiveTurns.Contains(turn) || !turn.CanForkResponse ||
            !turn.HasAssistantText || Threads.FirstOrDefault(t => t.ThreadId == current.ThreadId) is not { } loaded ||
            loaded.LocalSideChatParentId is not null || loaded.ProjectId != current.ProjectId || !IsAvailableLocalThread(loaded))
            return null;
        var record = turn.Record;
        return loaded.Turns.Any(item => item.TurnId == record.TurnId && item.AssistantMarkdown == record.AssistantMarkdown &&
            item.WorkLog?.FinalMarkdown == record.WorkLog?.FinalMarkdown && item.Execution?.Status == record.Execution?.Status)
            ? loaded : null;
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
            HasPendingPreviewAction || _composerImports > 0 || _creatingThread || IsSavingCurrentComposerQueue ||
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
        !IsModelPickerOpen && !HasPendingPreviewAction && !_creatingThread && !IsSavingCurrentComposerQueue &&
        turn.CanEditPrompt && ActiveTurns.Contains(turn);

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
            opening = ComposerContextPresentation.GraphemePrefix(opening, maxExcerpt - 1).TrimEnd() + "…";
        }
        return new(threadId, turn.Record.TurnId, opening);
    }

    private static TurnReplyReference? RestoreComposerReplyReference(ThreadRecord thread, string? sourceKey)
    {
        if (ComposerContextPresentation.FindStoredLocalReplySource(thread, sourceKey) is not { } source) return null;
        return source.ActivityId is null ? CreateComposerReplyReference(thread.ThreadId, new ChatTurnViewModel(source.Turn))
            : ToolStepCitation.Create(thread.ThreadId, source.Turn, source.ActivityId);
    }

    private bool ValidateComposerReplyForSend(string? threadId, TurnReplyReference? reply)
    {
        if (reply is null) return true;
        try
        {
            var owner = threadId != reply.ThreadId ? null : PersistentEngine is { } store ? store.GetThread(reply.ThreadId)
                : _engine.GetThread(reply.ThreadId);
            if (ComposerContextPresentation.FindLocalReplySource(owner, threadId, reply) is { } origin)
            {
                var expected = reply.ActivityId is { } activityId
                    ? ToolStepCitation.Create(reply.ThreadId, origin, activityId)
                    : CreateComposerReplyReference(reply.ThreadId, new ChatTurnViewModel(origin));
                if (expected == reply) return true;
            }
        }
        catch (DbException) { }
        if (ActiveThread?.ThreadId == threadId)
            AttachmentFeedback = UiText.T(reply.ActivityId is null ? MissingReplySourceFeedback : MissingActivityReplySourceFeedback);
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
    private void OpenReplySource(TurnReplyReference? reply) => OpenReplySourceCore(reply, null);

    internal void OpenSentTimelineReplySource(ChatTurnViewModel sender, Action releaseTimeline)
    {
        if (ActiveTurns.Contains(sender)) OpenReplySourceCore(sender.ReplyTo, releaseTimeline);
    }

    private void OpenReplySourceCore(TurnReplyReference? reply, Action? releaseTimeline)
    {
        if (reply is null) return;
        if (reply.ActivityId is { } activityId)
        {
            OpenActivityReplySource(reply, activityId);
            return;
        }
        // An assistant reply is a stored reference owned by this conversation,
        // not a navigation link authored in markdown or a way to select another thread.
        if (ActiveThread?.ThreadId != reply.ThreadId || !ValidateComposerReplyForSend(reply.ThreadId, reply))
        {
            AttachmentFeedback = UiText.T(MissingReplySourceFeedback);
            return;
        }

        bool SourceIsVisible() => ActiveTurns.Any(turn => turn.Record.TurnId == reply.TurnId && turn.HasFinalReply);
        if (!SourceIsVisible() &&
            (releaseTimeline is null || !TryRetainReplySourceHistory(reply.TurnId, releaseTimeline)))
            LoadEarlierHistory(reply.TurnId);
        if (ActiveThread?.ThreadId != reply.ThreadId || !SourceIsVisible())
        {
            AttachmentFeedback = UiText.T(MissingReplySourceFeedback);
            return;
        }

        if (AttachmentFeedback == UiText.T(MissingReplySourceFeedback)) AttachmentFeedback = "";
        AssistantMessageRequested?.Invoke(reply.TurnId);
    }

    private (string Location, string Raw)? CaptureSidebarResponseForkGroup(ThreadRecord source, ChatTurnViewModel turn)
    {
        if (!IsConversationWindowForeground || IsStaticPreview || IsScheduledWorker || IsOrchestrationClosing ||
            IsImportedPreview || IsViewingNativeAgent || IsOverlayOpen || IsSettingsOpen || IsRightPanelMaximized ||
            (IsRightPanelOpen && IsSideThreadTab) ||
            PersistentEngine is not { } store || source is not { Status: ThreadStatus.Completed,
                ForkedFrom: null, InteractionMode: InteractionMode.Default } ||
            !ReferenceEquals(ActiveThread, source) || !ReferenceEquals(UniqueThreadVisitOwner(source.ThreadId), source) ||
            LocalThreadVisit(source) is not { } visit ||
            !ReferenceEquals(CurrentProject, UniqueThreadVisitProject(visit.ProjectId)) ||
            turn.IsLive || turn.Record.IsInherited || !turn.CanForkResponse ||
            source.Turns.Where(item => item.TurnId == turn.Record.TurnId).Take(2).ToArray() is not [var shown] ||
            shown.AssistantMarkdown != turn.Record.AssistantMarkdown ||
            shown.WorkLog?.FinalMarkdown != turn.Record.WorkLog?.FinalMarkdown ||
            shown.Execution?.Status != turn.Record.Execution?.Status || shown.IsInherited ||
            VisibleRecentThreads.Where(row => ReferenceEquals(row.Thread, source)).Take(2).ToArray() is not [var owner] ||
            !CanGroupSidebarActiveRow(owner) || _delegations.ListByParent(source.ThreadId).Any(task => task.IsActive) ||
            _sidebarActiveGroups is not { Enabled: true } cached)
            return null;
        try
        {
            var raw = store.ReadSetting(SidebarActiveGroupDocument.Key);
            if (raw is null || !SidebarActiveGroupDocument.TryRead(raw, out var current) || !current.Enabled ||
                current.Revision != cached.Revision || current.Version != cached.Version ||
                current.Projects.Length != cached.Projects.Length ||
                !current.Projects.Zip(cached.Projects).All(pair => pair.First.ProjectId == pair.Second.ProjectId &&
                    pair.First.Groups.SequenceEqual(pair.Second.Groups) && pair.First.Members.SequenceEqual(pair.Second.Members)))
                return null;
            return (visit.Location, raw);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal void ForkFromResponse(ChatTurnViewModel turn)
    {
        if (!CanWriteMainConversation || HasProviderQuestion || ActiveThread is not { } source || !ActiveTurns.Contains(turn) || !turn.CanForkResponse) return;

        try
        {
            var title = string.Format(UiText.T("{0} 的分叉"), source.Title);
            ThreadRecord fork;
            if (PersistentEngine is { } store && CaptureSidebarResponseForkGroup(source, turn) is { } group)
            {
                fork = store.ForkLocalResponseWithSidebarGroup(source, turn.Record.TurnId, title,
                    group.Location, group.Raw, out var grouped);
                if (grouped) _sidebarActiveGroupsLoaded = false;
            }
            else fork = _engine.ForkThread(source, turn.Record.TurnId, title);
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
