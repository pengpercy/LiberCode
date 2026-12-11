using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record QueuedEdit(string ThreadId, QueuedPrompt Prompt, long Visit, bool EmptyDraft);
    private QueuedEdit? _queueEdit;
    private static readonly ComposerDraftWriteGuard MissingQueuedEditDraft = new(null, null, null);
    private bool _queueEditDraftChanged;
    [ObservableProperty] private string _queuedEditText = "";
    public bool IsEditingQueuedPrompt => _queueEdit is { } edit && ActiveThread?.ThreadId == edit.ThreadId;
    public string QueueHeaderLabel => TimelineWorkText.Format("排队消息（{0}）", QueuedPrompts.Count);

    private void OpenQueuedPromptEditor(string threadId, QueuedPrompt prompt)
    {
        if (_queueEdit is not null) CancelQueuedPromptEdit();
        _queueEdit = new(threadId, prompt, _composerDraftVisit, CanRecoverQueuedEditToEmptyDraft(threadId) &&
            QueueEditPersistentDraftIsAbsent(threadId));
        _queueEditDraftChanged = false;
        PropertyChanged += TrackQueuedEditDraftProperty;
        Attachments.CollectionChanged += TrackQueuedEditDraftAttachments;
        QueuedEditText = prompt.Text;
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void CancelQueuedPromptEdit()
    {
        PropertyChanged -= TrackQueuedEditDraftProperty;
        Attachments.CollectionChanged -= TrackQueuedEditDraftAttachments;
        _queueEdit = null;
        QueuedEditText = "";
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void SaveQueuedPromptEdit()
    {
        if (!IsEditingQueuedPrompt || _queueEdit is not { } edit || IsSavingCurrentComposerQueue) return;
        var index = QueuedPrompts.IndexOf(edit.Prompt);
        if (index < 0)
        {
            EndExpiredQueuedPromptEdit(edit);
            return;
        }
        var text = ComposerSlashCommands.TextForSubmission(QueuedEditText);
        if (string.IsNullOrWhiteSpace(text) && edit.Prompt.Submission.Attachments.Count == 0 ||
            !ComposerSubmissionValidator.ValidateProviderTurn(text, edit.Prompt.Submission.ReplyTo).CanDispatch)
        {
            AttachmentFeedback = UiText.T("请检查排队消息内容或长度，编辑尚未保存。");
            return;
        }
        if (PersistentEngine is { } store &&
            !SaveComposerQueueChange(() => store.TryEditComposerPromptText(ToStoredPrompt(edit.ThreadId, edit.Prompt), text)))
        {
            AttachmentFeedback = UiText.T("排队消息已变更，未保存编辑。");
            return;
        }
        var reviewCommand = StoredComposerPrompt.RequiresCommandReview(text);
        QueuedPrompts[index] = edit.Prompt with
        {
            // Text changes can't grant a new provider action or change model, identity or ceilings.
            Submission = edit.Prompt.Submission with { Text = text, Actions = [] },
            NeedsContentReview = reviewCommand
        };
        CancelQueuedPromptEdit();
        AttachmentFeedback = "";
        NotifyQueue();
    }

    internal bool TryStashQueuedPromptEdit()
    {
        if (!IsEditingQueuedPrompt || _queueEdit is not { } edit || ComposerStashBlocked ||
            PersistentEngine is not { } store || edit.Prompt.Submission.ComposerQueueId is not { } id ||
            edit.Prompt.Submission.ThreadDelivery is not null || !_queues.TryGetValue(edit.ThreadId, out var queue) ||
            !queue.Contains(edit.Prompt))
            return false;

        // Stash is not a send: preserve the edited text exactly, including indent.
        var body = QueuedEditText;
        var expected = ToStoredPrompt(edit.ThreadId, edit.Prompt) with { Id = id };
        if (expected.ReplyTurnId is null && edit.Prompt.SavedQueueReplyKey is { } savedReply)
            expected = expected with { ReplyTurnId = savedReply };
        if (expected.Attachments?.Length != edit.Prompt.Submission.Attachments.Count ||
            (string.IsNullOrWhiteSpace(body) && expected.ReplyTurnId is null && expected.Attachments is not { Length: > 0 }) ||
            !ComposerSubmissionValidator.ValidateProviderTurn(body, edit.Prompt.Submission.ReplyTo).CanDispatch)
        {
            AttachmentFeedback = UiText.T("请检查排队消息内容或长度，编辑尚未保存。");
            return false;
        }

        if (!SaveComposerQueueChange(() => store.TryMoveEditedComposerPromptToStash(expected, body))) return false;
        // End editing before removing the item so the ordinary queue refresh
        // cannot treat this intentional move as an expired edit to recover.
        CancelQueuedPromptEdit();
        queue.Remove(edit.Prompt);
        AttachmentFeedback = UiText.T("提示词已暂存。输入框为空时再次使用暂存命令即可取回。");
        NotifyQueue();
        return true;
    }

    [RelayCommand]
    private void DemoteQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (index < 0 || index >= QueuedPrompts.Count - 1 || ActiveThread is not { } thread) return;
        var order = QueuedPrompts.ToList();
        order.RemoveAt(index);
        order.Insert(index + 1, prompt);
        if (!PersistQueueMove(thread.ThreadId, order)) return;
        QueuedPrompts.Move(index, index + 1);
    }

    private void TrackQueuedEditDraftProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ComposerText) or nameof(ReplyDraft)) _queueEditDraftChanged = true;
    }

    private void TrackQueuedEditDraftAttachments(object? sender, NotifyCollectionChangedEventArgs args) =>
        _queueEditDraftChanged = true;

    private bool CanRecoverQueuedEditToEmptyDraft(string threadId) =>
        ActiveThread?.ThreadId == threadId && ComposerText.Length == 0 && Attachments.Count == 0 && ReplyDraft is null &&
        !ComposerImportInProgress() && !IsBrowsingComposerHistory && !_archivedThreads.Contains(threadId) &&
        !_missingRestoredComposerReplies.ContainsKey(threadId) && !_composerTextDraftRetries.ContainsKey(threadId) &&
        (_pendingComposerTextDraft is not { IsProject: false } pending || pending.Id != threadId);

    private bool QueueEditPersistentDraftIsAbsent(string threadId)
    {
        try { return PersistentEngine is not { } store || store.ReadComposerDraftWriteGuard(threadId) == MissingQueuedEditDraft; }
        catch (DbException) { return false; }
    }

    private void EndExpiredQueuedPromptEdit(QueuedEdit edit)
    {
        if (!ReferenceEquals(_queueEdit, edit)) return;
        var text = QueuedEditText;
        var canKeep = edit.EmptyDraft && !_queueEditDraftChanged && edit.Visit == _composerDraftVisit &&
            !IsSavingCurrentComposerQueue && CanRecoverQueuedEditToEmptyDraft(edit.ThreadId) &&
            _queues.TryGetValue(edit.ThreadId, out var queue) && !queue.Any(prompt => prompt.Id == edit.Prompt.Id) &&
            !string.IsNullOrWhiteSpace(text) && text != edit.Prompt.Text &&
            !StoredComposerPrompt.RequiresCommandReview(text.TrimStart()) &&
            ComposerSubmissionValidator.ValidateProviderTurn(text, null).CanDispatch;
        CancelQueuedPromptEdit();
        if (canKeep && _queueEdit is null && edit.Visit == _composerDraftVisit &&
            CanRecoverQueuedEditToEmptyDraft(edit.ThreadId) && _queues.TryGetValue(edit.ThreadId, out var currentQueue) &&
            !currentQueue.Any(prompt => prompt.Id == edit.Prompt.Id))
        {
            try
            {
                // An empty visual draft does not establish ownership of a sibling window's durable draft.
                if (PersistentEngine is not { } store ||
                    store.TryRetryComposerDraftWrite(edit.ThreadId, MissingQueuedEditDraft, text))
                {
                    SetComposerDraftFields(text, null, persist: false);
                    AttachmentFeedback = UiText.T("排队消息已离开队列，编辑内容已保留为草稿。");
                    return;
                }
            }
            catch (DbException) { }
        }
        AttachmentFeedback = UiText.T("排队消息已变更，未保存编辑。");
    }

    private void RefreshQueuedPromptEditor()
    {
        if (_queueEdit is { } edit)
        {
            if (ActiveThread?.ThreadId != edit.ThreadId || edit.Visit != _composerDraftVisit) CancelQueuedPromptEdit();
            else if (!QueuedPrompts.Contains(edit.Prompt)) EndExpiredQueuedPromptEdit(edit);
        }
        OnPropertyChanged(nameof(QueueHeaderLabel));
    }
}
