using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

internal sealed record ParkedQueuedEditRecovery(StoredComposerPrompt Original, string Text);

public sealed class QueuedEditAttachmentRow
{
    internal QueuedEditAttachmentRow(ComposerAttachment attachment, int index) =>
        (Label, Index) = (attachment.DisplayName, index);

    public string Label { get; }
    public string RemoveLabel => TimelineWorkText.Format("从排队消息移除附件 {0}", Label);
    internal int Index { get; }
}

public sealed partial class MainWindowViewModel
{
    private sealed record QueuedEdit(string ThreadId, QueuedPrompt Prompt, long Visit, bool EmptyDraft);
    private QueuedEdit? _queueEdit;
    private static readonly ComposerDraftWriteGuard MissingQueuedEditDraft = new(null, null, null);
    private bool _queueEditDraftChanged;
    private readonly SortedSet<int> _queuedEditRemovedAttachments = [];
    [ObservableProperty] private IReadOnlyList<QueuedEditAttachmentRow> _queuedEditAttachmentRows = [];

    private bool CanRemoveQueuedEditAttachments(QueuedPrompt prompt) =>
        PersistentEngine is not null && !prompt.NeedsReview && !prompt.NeedsContentReview &&
        prompt.Submission is { ThreadDelivery: null, PreparedAttachments: null, ReviewSnapshot: null,
            ReplyTo: null, Actions.Count: 0 } &&
        prompt.SavedQueueReplyKey is null && prompt.Submission.ComposerQueueId == prompt.Id &&
        prompt.Submission.Attachments.All(attachment => attachment.QueueSnapshot is not null);

    private void ShowQueuedEditAttachments(QueuedPrompt prompt) =>
        QueuedEditAttachmentRows = CanRemoveQueuedEditAttachments(prompt)
            ? prompt.Submission.Attachments.Select((attachment, index) => new QueuedEditAttachmentRow(attachment, index))
                .Where(row => !_queuedEditRemovedAttachments.Contains(row.Index)).ToArray()
            : [];

    [RelayCommand]
    private void RemoveQueuedEditAttachment(QueuedEditAttachmentRow? row)
    {
        // A detached button from a prior visit must not remove an item from a
        // newly opened editor, even if it has the same index.
        if (_queueEdit is not { } edit || !IsEditingQueuedPrompt || edit.Visit != _composerDraftVisit ||
            IsSavingCurrentComposerQueue || !CanRemoveQueuedEditAttachments(edit.Prompt) || row is null ||
            !QueuedEditAttachmentRows.Contains(row) || !QueuedPrompts.Contains(edit.Prompt)) return;
        _queuedEditRemovedAttachments.Add(row.Index);
        QueuedEditAttachmentRows = QueuedEditAttachmentRows.Where(item => !ReferenceEquals(item, row)).ToArray();
    }
    [ObservableProperty] private string _queuedEditText = "";
    [ObservableProperty] private ModelSelection? _queuedEditSelection;
    [ObservableProperty] private ProjectModelOption? _queuedEditRouteChoice;
    [ObservableProperty] private IReadOnlyList<ProjectModelOption> _queuedEditRouteChoices = [];
    partial void OnQueuedEditRouteChoiceChanged(ProjectModelOption? value) => QueuedEditSelection = value?.Selection;
    public bool IsEditingQueuedPrompt => _queueEdit is { } edit && ActiveThread?.ThreadId == edit.ThreadId;
    public string QueueHeaderLabel => TimelineWorkText.Format("排队消息（{0}）", QueuedPrompts.Count);

    private IReadOnlyList<ProjectModelOption> ReadQueuedEditRouteChoices(string threadId)
    {
        var result = new List<ProjectModelOption> { new(UiText.T("保留排队消息的原模型"), null) };
        if (Threads.FirstOrDefault(t => t.ThreadId == threadId) is not { } thread) return result;
        var project = Projects.FirstOrDefault(p => p.Id == thread.ProjectId);
        foreach (var provider in ProvidersForProject(project).Where(p => HasUsablePickerModels(p) &&
            !ComposerModelOptionPolicy.RequiresLiveOptions(p.Driver) && !IsProjectProviderDisabled(thread.ProjectId, p.InstanceId)))
        foreach (var model in provider.Models)
        foreach (var effort in model.EffortLevels.Prepend(model.DefaultEffort).Distinct(StringComparer.Ordinal))
        foreach (var tier in new string?[] { null }.Concat(model.ServiceTiers?.Select(item => item.Id) ?? []).Distinct(StringComparer.Ordinal))
        {
            var target = new ModelSelection(provider.InstanceId, provider.Driver, model.Id, effort, tier);
            if (ComposerModelOptionPolicy.ValidateCatalogSelection(target, model, restore: false) == target)
                result.Add(new(string.Join(" · ", new[] { provider.DisplayName, provider.InstanceId, model.Label,
                    effort.Length == 0 ? null : UiText.T(effort), tier is null ? null : UiText.T(tier) }.OfType<string>()), target));
        }
        return result.DistinctBy(choice => choice.Selection).ToArray();
    }

    private void OpenQueuedPromptEditor(string threadId, QueuedPrompt prompt)
    {
        if (_queueEdit is not null) CancelQueuedPromptEdit();
        _queueEdit = new(threadId, prompt, _composerDraftVisit, CanRecoverQueuedEditToEmptyDraft(threadId) &&
            QueueEditPersistentDraftIsAbsent(threadId));
        _queueEditDraftChanged = false;
        PropertyChanged += TrackQueuedEditDraftProperty;
        Attachments.CollectionChanged += TrackQueuedEditDraftAttachments;
        QueuedEditText = prompt.Text;
        ShowQueuedEditAttachments(prompt);
        QueuedEditRouteChoices = ReadQueuedEditRouteChoices(threadId);
        QueuedEditRouteChoice = QueuedEditRouteChoices[0];
        QueuedEditSelection = null;
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void CancelQueuedPromptEdit()
    {
        PropertyChanged -= TrackQueuedEditDraftProperty;
        Attachments.CollectionChanged -= TrackQueuedEditDraftAttachments;
        _queueEdit = null;
        _queuedEditRemovedAttachments.Clear();
        QueuedEditAttachmentRows = [];
        QueuedEditText = "";
        QueuedEditRouteChoice = null;
        QueuedEditSelection = null;
        QueuedEditRouteChoices = [];
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void SaveQueuedPromptEdit() => TrySaveQueuedPromptEdit();

    internal bool TrySaveQueuedPromptEdit()
    {
        if (!IsEditingQueuedPrompt || _queueEdit is not { } edit ||
            edit.Visit != _composerDraftVisit || IsSavingCurrentComposerQueue) return false;
        var index = QueuedPrompts.IndexOf(edit.Prompt);
        if (index < 0)
        {
            EndExpiredQueuedPromptEdit(edit);
            return false;
        }
        var text = ComposerSlashCommands.TextForSubmission(QueuedEditText);
        if (ComposerSlashCommands.TryParseLeading(text.TrimStart(), out var invocation) &&
            invocation.Name.Equals("feedback", StringComparison.OrdinalIgnoreCase))
        {
            AttachmentFeedback = UiText.T("此命令不可用，草稿已保留。");
            return false;
        }
        if (ComposerTriggerDetection.TryParseSideChat(text, out _))
        {
            AttachmentFeedback = UiText.T("请从主输入框发起侧聊，排队消息未更改。");
            return false;
        }
        var removed = _queuedEditRemovedAttachments.ToArray();
        var attachments = edit.Prompt.Submission.Attachments;
        if (removed.Length != 0 && !CanRemoveQueuedEditAttachments(edit.Prompt)) return false;
        if (string.IsNullOrWhiteSpace(text) && attachments.Count == removed.Length ||
            !ComposerSubmissionValidator.ValidateProviderTurn(text, edit.Prompt.Submission.ReplyTo).CanDispatch)
        {
            AttachmentFeedback = UiText.T("请检查排队消息内容或长度，编辑尚未保存。");
            return false;
        }
        var target = QueuedEditSelection;
        if (target is not null && !ReadQueuedEditRouteChoices(edit.ThreadId).Any(choice => choice.Selection == target))
        {
            AttachmentFeedback = UiText.T("所选提供方、模型或选项已不可用，未保存编辑。");
            return false;
        }
        var original = ToStoredPrompt(edit.ThreadId, edit.Prompt);
        if (original.ReplyTurnId is null && edit.Prompt.SavedQueueReplyKey is { } saved)
            original = original with { ReplyTurnId = saved };
        if (PersistentEngine is { } store &&
            !SaveComposerQueueChange(() => store.TryEditComposerPrompt(original, text, target, removed)))
        {
            AttachmentFeedback = UiText.T("排队消息已变更，未保存编辑。");
            return false;
        }
        var reviewCommand = StoredComposerPrompt.RequiresCommandReview(text);
        QueuedPrompts[index] = edit.Prompt with
        {
            // A removal can only discard selected owned snapshots; it never replaces retained bytes or authority.
            Selection = target ?? edit.Prompt.Selection,
            Submission = edit.Prompt.Submission with
            {
                Text = text, ProviderId = target?.InstanceId ?? edit.Prompt.Submission.ProviderId, Actions = [],
                Attachments = removed.Length == 0 ? attachments :
                    attachments.Where((_, index) => Array.BinarySearch(removed, index) < 0).ToArray()
            },
            NeedsContentReview = reviewCommand
        };
        CancelQueuedPromptEdit();
        AttachmentFeedback = "";
        NotifyQueue();
        return true;
    }

    internal bool TryStashQueuedPromptEdit()
    {
        if (!IsEditingQueuedPrompt || _queueEdit is not { } edit || ComposerStashBlocked ||
            PersistentEngine is not { } store || edit.Prompt.Submission.ComposerQueueId is not { } id ||
            edit.Prompt.Submission.ThreadDelivery is not null || !_queues.TryGetValue(edit.ThreadId, out var queue) ||
            !queue.Contains(edit.Prompt))
            return false;

        // This transition still moves the original attachment snapshot.
        // Require explicit Save rather than silently reintroducing removed files.
        if (_queuedEditRemovedAttachments.Count != 0)
        {
            AttachmentFeedback = UiText.T("请先保存排队消息的附件更改，再暂存。");
            return false;
        }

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
        NotifyQueue();
    }

    private void TrackQueuedEditDraftProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ComposerText) or nameof(ReplyDraft)) _queueEditDraftChanged = true;
    }

    private void TrackQueuedEditDraftAttachments(object? sender, NotifyCollectionChangedEventArgs args) =>
        _queueEditDraftChanged = true;

    private bool CanRecoverQueuedEditToEmptyDraft(string threadId) =>
        ActiveThread?.ThreadId == threadId && QueuedEditEditorDraftIsEmpty(threadId);

    // The change notification has already selected the next thread, but its
    // composer has not been restored yet. Inspect the outgoing editor by ID.
    private bool QueuedEditEditorDraftIsEmpty(string threadId) =>
        ComposerText.Length == 0 && Attachments.Count == 0 && ReplyDraft is null &&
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

    private sealed record SuspendedQueuedEdit(QueuedPrompt Prompt, string Text, ProjectModelOption? Route, bool DraftWasEmpty, int[] RemovedAttachments);
    private readonly Dictionary<string, SuspendedQueuedEdit> _suspendedQueuedEdits = new(StringComparer.Ordinal);

    private void SuspendQueuedPromptEdit(string? outgoing)
    {
        if (_queueEdit is not { } edit || edit.ThreadId != outgoing) return;
        if (edit.Visit == _composerDraftVisit && !IsOrchestrationClosing &&
            edit.Prompt is { NeedsReview: false, NeedsContentReview: false } && edit.Prompt.Submission.ThreadDelivery is null &&
            _queues.TryGetValue(edit.ThreadId, out var queue) && queue.Contains(edit.Prompt))
        {
            if (_suspendedQueuedEdits.Count >= 32 && !_suspendedQueuedEdits.ContainsKey(edit.ThreadId))
                _suspendedQueuedEdits.Remove(_suspendedQueuedEdits.Keys.First());
            var empty = edit.EmptyDraft && !_queueEditDraftChanged && !_composerDraftOperations.IsBusy(edit.ThreadId) &&
                QueuedEditEditorDraftIsEmpty(edit.ThreadId) && QueueEditPersistentDraftIsAbsent(edit.ThreadId);
            _suspendedQueuedEdits[edit.ThreadId] = new(edit.Prompt, QueuedEditText, QueuedEditRouteChoice, empty, _queuedEditRemovedAttachments.ToArray());
        }
        CancelQueuedPromptEdit();
    }

    private ParkedQueuedEditRecovery? TakeParkedQueuedEditForDispatch(string owner, QueuedPrompt prompt)
    {
        if (prompt.Submission.ComposerQueueId is not { } id || !_suspendedQueuedEdits.TryGetValue(owner, out var edit) ||
            edit.Prompt.Id != id || !edit.DraftWasEmpty || edit.Route?.Selection is not null ||
            edit.Prompt.Submission.Attachments.Count != 0 || edit.Prompt.Submission.ReplyTo is not null ||
            edit.Prompt.SavedQueueReplyKey is not null || ActiveThread?.ThreadId == owner)
            return null;

        // Only the window that won this exact claim can carry the edit to
        // the eventual acceptance. Returning to A before the acknowledgment
        // must not erase the offer just because the queued row isn't visible.
        _suspendedQueuedEdits.Remove(owner);
        return new(ToStoredPrompt(owner, edit.Prompt), edit.Text);
    }

    private static bool QueueDispatchWasAccepted(ProviderDriverKind provider, ProviderStreamEvent evidence) =>
        provider switch
        {
            // These exact adapter receipts do not treat startup metadata or a
            // local claimed row as proof that the original request reached it.
            ProviderDriverKind.Codex or ProviderDriverKind.Cursor => ProviderPromptDelivery.IsConfirmed(provider, evidence.Text, evidence),
            _ => evidence.Kind is ProviderStreamEventKind.TextDelta or ProviderStreamEventKind.ReasoningDelta or
                ProviderStreamEventKind.ToolCallStarted or ProviderStreamEventKind.Completed
        };

    private bool RecoverParkedQueuedEditAfterAcceptance(ParkedQueuedEditRecovery edit)
    {
        var owner = edit.Original.ThreadId;
        if (IsOrchestrationClosing || PersistentEngine is not { } store || _archivedThreads.Contains(owner) ||
            _composerTextDraftRetries.ContainsKey(owner) || _drafts.GetValueOrDefault(owner) is { Length: > 0 } ||
            _draftAttachments.GetValueOrDefault(owner) is { Length: > 0 } || _replyDrafts.ContainsKey(owner))
            return true;
        var visible = ActiveThread?.ThreadId == owner;
        if (visible && (!CanRecoverQueuedEditToEmptyDraft(owner) || IsSavingCurrentComposerQueue)) return true;

        try
        {
            if (!store.TryRecoverStartedQueueEdit(edit.Original, edit.Text)) return true;
            // A kept draft is ordinary and unsent. Reload that durable value
            // on a later visit, or update only A's still-empty visible editor.
            _drafts.Remove(owner);
            _draftAttachments.Remove(owner);
            _replyDrafts.Remove(owner);
            if (visible)
            {
                SetComposerDraftFields(edit.Text, null, persist: false);
                AttachmentFeedback = UiText.T("排队消息已离开队列，编辑内容已保留为草稿。");
            }
            return true;
        }
        catch (DbException)
        {
            // A later event of this already-accepted run can retry the same
            // compare-and-insert, without touching the original submission.
            return false;
        }
    }

    private void TryResumeQueuedPromptEdit()
    {
        if (_queueEdit is not null || ActiveThread is not { } owner ||
            !_suspendedQueuedEdits.Remove(owner.ThreadId, out var saved) || IsOrchestrationClosing ||
            !CanWriteMainConversation || IsSavingCurrentComposerQueue || !QueuedPrompts.Contains(saved.Prompt)) return;
        if (PersistentEngine is { } store)
        {
            var expected = ToStoredPrompt(owner.ThreadId, saved.Prompt);
            if (expected.ReplyTurnId is null && saved.Prompt.SavedQueueReplyKey is { } key)
                expected = expected with { ReplyTurnId = key };
            try { if (!store.MatchesUnclaimedComposerPromptForEdit(expected)) return; }
            catch (DbException) { return; }
        }
        OpenQueuedPromptEditor(owner.ThreadId, saved.Prompt);
        // A prior visit cannot establish that the main draft stayed empty.
        _queueEdit = _queueEdit! with { EmptyDraft = false };
        QueuedEditText = saved.Text;
        if (saved.RemovedAttachments.Length != 0 && CanRemoveQueuedEditAttachments(saved.Prompt))
        {
            _queuedEditRemovedAttachments.UnionWith(saved.RemovedAttachments);
            ShowQueuedEditAttachments(saved.Prompt);
        }
        if (saved.Route is { Selection: { } route } priorChoice)
        {
            if (QueuedEditRouteChoices.FirstOrDefault(option => option.Selection == route) is { } choice)
                QueuedEditRouteChoice = choice;
            else
            {
                // Keep the authored choice visible. Explicit Save checks a fresh
                // catalogue and will require a valid replacement if unavailable.
                QueuedEditRouteChoices = [.. QueuedEditRouteChoices, priorChoice];
                QueuedEditRouteChoice = priorChoice;
            }
        }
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
