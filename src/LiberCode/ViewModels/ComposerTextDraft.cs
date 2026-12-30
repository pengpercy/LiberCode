using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _composerTextDraftTimer;
    private DispatcherTimer? _composerTextDraftRetryTimer;
    private readonly Dictionary<string, ComposerTextDraftRetry> _composerTextDraftRetries = new(StringComparer.Ordinal);
    private sealed record ComposerTextDraftRetry(string Text, string? ReplyTurnId,
        ComposerQueueAttachment[] Files, ComposerDraftWriteGuard Guard);
    private (string Id, bool IsProject, string Text, string? ReplyTurnId, ComposerQueueAttachment[] Files)? _pendingComposerTextDraft;
    private ComposerDraftWriteGuard? _pendingComposerDraftGuard;
    private long _composerDraftVisit;
    internal long ComposerDraftVisit => _composerDraftVisit;
    private readonly ComposerDraftOperations _composerDraftOperations = new();
    private readonly Dictionary<string, string> _projectComposerDraftRevisions = new(StringComparer.Ordinal);
    private sealed record ProjectComposerDraftSnapshot(string ProjectId, string Context, string Text, string? Revision);
    private bool _restoringComposerTextDraft;
    private readonly Dictionary<string, string> _missingRestoredComposerReplies = new(StringComparer.Ordinal);

    partial void OnComposerTextChanged(string value)
    {
        _composerVoiceTextRevision++;
        if (!_restoringComposerTextDraft) _pendingSidebarPark = null;
        PruneComposerDraftPullRequests(value);
        NotifyQueueOnlyFollowUp();
        if (ActiveThread is { } thread && _nativeFollowUps.GetValueOrDefault(thread.ThreadId)?.Registration?.PiCompactScope is not null)
            OnPropertyChanged(nameof(CanSteer));
        if (_applyingComposerHistory)
        {
            UpdateCitationCommentLengthFeedback();
            return;
        }
        _composerHistoryPosition = null;
        SaveComposerDraftFields(persistImmediately: value.Length == 0);
        UpdateCitationCommentLengthFeedback();
    }

    partial void OnReplyDraftChanged(TurnReplyReference? value)
    {
        if (!_restoringComposerTextDraft && ComposerContextId is { } context)
            _missingRestoredComposerReplies.Remove(context);
        AdoptComposerDraftMetadataChange();
        NotifyQueueOnlyFollowUp();
        UpdateCitationCommentLengthFeedback();
    }

    private void AdoptComposerDraftMetadataChange()
    {
        _composerHistoryPosition = null;
        SaveComposerDraftFields(persistImmediately: true);
    }

    private void SaveComposerDraftFields(bool persistImmediately)
    {
        if (_restoringComposerTextDraft || PersistentEngine is null) return;

        // Capture the owner at edit time, not when the callback runs.
        if (ActiveThread is { } thread)
        {
            if (_pendingComposerTextDraft is not { IsProject: false } pending || pending.Id != thread.ThreadId)
            {
                // The delay is part of this local edit. Capture the stored
                // baseline now, not after another window or a late import writes.
                _pendingComposerDraftGuard = null;
                try { _pendingComposerDraftGuard = PersistentEngine.ReadComposerDraftWriteGuard(thread.ThreadId); }
                catch (DbException) { }
            }
            var replyTurnId = ReplyDraft is { } reply && reply.ThreadId == thread.ThreadId ? ToolStepCitation.StorageKey(reply) : null;
            _composerTextDraftRetries.Remove(thread.ThreadId);
            _pendingComposerTextDraft = (thread.ThreadId, false, ComposerText, replyTurnId, CachedDraftAttachments());
        }
        else if (DraftProject is { IsArchived: false } project)
        {
            _pendingComposerTextDraft = (project.Id, true, ComposerText, null, CachedDraftAttachments());
        }
        else return;
        if (persistImmediately)
        {
            FlushComposerTextDraft();
            return;
        }

        if (_composerTextDraftTimer is null)
        {
            _composerTextDraftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _composerTextDraftTimer.Tick += (_, _) => FlushComposerTextDraft();
        }
        _composerTextDraftTimer.Stop();
        _composerTextDraftTimer.Start();
    }

    private void FlushComposerTextDraft()
    {
        _composerTextDraftTimer?.Stop();
        if (_pendingComposerTextDraft is not { } draft || PersistentEngine is not { } store)
            return;

        _pendingComposerTextDraft = null;
        var guard = draft.IsProject ? null : _pendingComposerDraftGuard;
        _pendingComposerDraftGuard = null;
        try
        {
            if (draft.IsProject)
            {
                var revision = store.WriteProjectComposerDraft(draft.Id, draft.Text,
                    _projectComposerDraftRevisions.GetValueOrDefault(draft.Id), draft.Files);
                // Do not treat a stale content write as a fresh empty slot. A
                // second edit from the same old editor must still fail closed.
                if (revision is not null || draft.Text.Length == 0 && draft.Files.Length == 0 &&
                    store.ReadProjectComposerDraft(draft.Id) is null)
                    RememberProjectComposerRevision(draft.Id, revision);
                else if (ActiveThread is null && DraftProject?.Id == draft.Id)
                    AttachmentFeedback = UiText.T("草稿已在另一窗口变更；当前输入未覆盖已保存草稿。");
                RefreshSidebarProjectDraftRows();
            }
            else
            {
                // An empty snapshot against an absent row has nothing to save.
                if (draft.Text.Length == 0 && draft.ReplyTurnId is null && draft.Files.Length == 0 &&
                    guard is { Body: null, ReplyTurnId: null, AttachmentsJson: null }) return;

                if ((guard is null || !store.TryRetryComposerDraftWrite(draft.Id, guard, draft.Text, draft.ReplyTurnId, draft.Files)) &&
                    ActiveThread?.ThreadId == draft.Id)
                    AttachmentFeedback = UiText.T("未能保存本机草稿；当前输入已保留，未覆盖已保存草稿。");
            }
        }
        catch (DbException exception)
        {
            // The live input remains available even if the local store is busy.
            Trace.TraceWarning("Could not save the local composer draft: {0}", exception.ErrorCode);
            if (guard is not null) QueueComposerTextDraftRetry(draft.Id, new(draft.Text, draft.ReplyTurnId, draft.Files, guard));
            if (draft.Files.Length > 0 && (draft.IsProject
                    ? ActiveThread is null && DraftProject?.Id == draft.Id
                    : ActiveThread?.ThreadId == draft.Id))
                AttachmentFeedback = UiText.T("附件未能写入本机草稿；当前输入仍保留。");
        }
    }

    private bool TryGetPendingStashGuard(string threadId, out ComposerDraftWriteGuard? expected)
    {
        expected = null;
        if (_pendingComposerTextDraft is not { IsProject: false } draft || draft.Id != threadId)
            return true;

        expected = _pendingComposerDraftGuard;
        return expected is not null;
    }

    private void ClearPendingStashEdit(string threadId)
    {
        if (_pendingComposerTextDraft is not { IsProject: false } draft || draft.Id != threadId)
            return;
        _composerTextDraftTimer?.Stop();
        _pendingComposerTextDraft = null;
        _pendingComposerDraftGuard = null;
    }

    private void QueueComposerTextDraftRetry(string owner, ComposerTextDraftRetry retry)
    {
        _composerTextDraftRetries[owner] = retry;
        if (_composerTextDraftRetryTimer is null)
        {
            _composerTextDraftRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _composerTextDraftRetryTimer.Tick += (_, _) => RetryComposerTextDrafts();
        }
        if (!_composerTextDraftRetryTimer.IsEnabled) _composerTextDraftRetryTimer.Start();
    }

    private void RetryComposerTextDrafts()
    {
        _composerTextDraftRetryTimer?.Stop();
        var retries = _composerTextDraftRetries.ToArray();
        _composerTextDraftRetries.Clear();
        if (_hostLifetime.IsCancellationRequested || PersistentEngine is not { } store) return;
        foreach (var (owner, draft) in retries)
        {
            try { store.TryRetryComposerDraftWrite(owner, draft.Guard, draft.Text, draft.ReplyTurnId, draft.Files); }
            catch (DbException exception)
            {
                Trace.TraceWarning("Could not retry the local composer draft: {0}", exception.ErrorCode);
            }
        }
    }

    private void SaveBackgroundDraftAttachment(string context, ProjectOption? project, ComposerAttachment file)
    {
        if (file.QueueSnapshot is not { } descriptor || PersistentEngine is not { } store) return;
        try
        {
            if (project is null) store.TryAppendComposerDraftAttachment(context, descriptor);
            else if (store.TryAppendProjectComposerDraftAttachment(project.Id, descriptor,
                _projectComposerDraftRevisions.GetValueOrDefault(project.Id)) is { } revision)
                RememberProjectComposerRevision(project.Id, revision);
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not save a background composer attachment: {0}", exception.ErrorCode);
        }
    }

    internal Func<ComposerAttachment, CancellationToken, Task<AttachmentSnapshotStatus>> ComposerSnapshotVerifier { get; set; } =
        static (file, token) => file.VerifySnapshotAsync(token);

    private bool IsSavingCurrentComposerQueue => _composerDraftOperations.IsBusy(ComposerContextId ?? "");

    private QueueSavingScope? TryBeginComposerQueueOperation()
    {
        var operation = _composerDraftOperations.TryBeginExclusive(ComposerContextId ?? "", _hostLifetime.Token);
        if (operation is null) return null;
        SendQueuedPromptNowCommand.NotifyCanExecuteChanged();
        RunQueuedPromptCommand.NotifyCanExecuteChanged();
        return new(this, operation);
    }

    private sealed class QueueSavingScope(MainWindowViewModel owner, ComposerDraftOperations.Operation operation) : IDisposable
    {
        public CancellationToken Token => operation.Token;

        public void Dispose()
        {
            operation.Dispose();
            // The active draft can be different now. Recompute, never clear another visit's busy flag.
            owner.SendQueuedPromptNowCommand.NotifyCanExecuteChanged();
            owner.RunQueuedPromptCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task<bool> VerifyComposerAttachmentsBeforeSendAsync(ComposerSubmission submission, CancellationToken token)
    {
        var context = ComposerContextId;
        var visit = _composerDraftVisit;
        var text = ComposerText;
        var selection = CurrentSelection();
        // This explicit send belongs to the unedited draft, not just its final
        // values. Undoing a change must not silently re-arm the original send.
        var edited = false;
        PropertyChanged += DraftChanged;
        Attachments.CollectionChanged += FilesChanged;
        try
        {
            foreach (var file in submission.Attachments)
            {
                var status = await ComposerSnapshotVerifier(file, token);
                if (token.IsCancellationRequested || ComposerContextId != context || _composerDraftVisit != visit) return false;
                if (edited || ComposerText != text || ReplyDraft != submission.ReplyTo ||
                    !Attachments.SequenceEqual(submission.Attachments))
                {
                    AttachmentFeedback = UiText.T("验证附件时输入有改动，请再发送一次。");
                    return false;
                }
                if (AttachmentSnapshotFeedback(status, forSend: true) is { } feedback)
                {
                    AttachmentFeedback = feedback;
                    return false;
                }
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        finally
        {
            PropertyChanged -= DraftChanged;
            Attachments.CollectionChanged -= FilesChanged;
        }

        void DraftChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName is nameof(ComposerText) or nameof(ReplyDraft))
                edited = true;
            // The picker refreshes this label for model options as well as
            // catalog updates. Reapplying the same choice is not an edit.
            else if (!edited && change.PropertyName == nameof(ActiveModelTriggerLabel) && !token.IsCancellationRequested &&
                ComposerContextId == context && _composerDraftVisit == visit)
                edited = CurrentSelection() != selection;
        }

        void FilesChanged(object? sender, NotifyCollectionChangedEventArgs change) =>
            edited = edited || !Attachments.SequenceEqual(submission.Attachments);
    }

    private void CancelComposerDraftOperations(string? context)
    {
        _ = CancelAndObserveAsync(context ?? "");
        // Cancellation detaches this draft's operations synchronously before
        // callbacks unwind. Recompute for the current owner, never clear its state.
        RunQueuedPromptCommand.NotifyCanExecuteChanged();
        async Task CancelAndObserveAsync(string key)
        {
            try { await _composerDraftOperations.CancelAsync(key); }
            catch (Exception ex) { Trace.TraceWarning("Could not cancel a composer draft operation: {0}", ex.GetType().Name); }
        }
    }

    private void RestoreComposerDraftFields(string? context)
    {
        // An async attachment check for an earlier visit must not send even
        // after a switch away and back to an identical, restored draft.
        InvalidateComposerVoice();
        CancelCitationComment();
        _composerDraftVisit++;
        CancelLocalIssueThreadPicker();
        ResetInspectorSqlite();
        ResetInspectorArchiveRasterScope();
        ResetInspectorSvg();
        ResetInspectorHtml();
        ResetInspectorWorkbook();
        ResetInspectorEpub();
        ResetInspectorDelimitedGrid();
        ResetInspectorOdt();
        if (_sidebarBulkUnpin is not null) SetSidebarBulkUnpin(null);
        RefreshProjectContentSearchScope();
        ResetVisibleContents(clearQuery: true);
        OnPropertyChanged(nameof(ComposerDraftVisit));
        if (context is null)
        {
            SetComposerDraftFields("", null, persist: false, files: []);
            return;
        }

        if (_drafts.TryGetValue(context, out var text))
        {
            var cachedReply = _replyDrafts.GetValueOrDefault(context);
            if (cachedReply is not null && (ActiveThread is not { } owningThread || owningThread.ThreadId != cachedReply.ThreadId ||
                RestoreComposerReplyReference(owningThread, ToolStepCitation.StorageKey(cachedReply)) != cachedReply))
            {
                _replyDrafts.Remove(context);
                _missingRestoredComposerReplies[context] = cachedReply.ActivityId is null
                    ? MissingReplySourceFeedback : MissingActivityReplySourceFeedback;
                cachedReply = null;
            }
            SetComposerDraftFields(text, cachedReply, persist: false,
                files: _draftAttachments.GetValueOrDefault(context) ?? []);
            _draftAttachments.Remove(context);
            if (cachedReply is null && _missingRestoredComposerReplies.TryGetValue(context, out var notice))
                AttachmentFeedback = UiText.T(notice);
            ShowMissingComposerAttachments();
            return;
        }

        TurnReplyReference? reply = null;
        ComposerAttachment[] files = [];
        if (ActiveThread is { } thread && context == thread.ThreadId && PersistentEngine is { } store)
        {
            try
            {
                if (store.ReadFullComposerDraftState(context) is { } saved)
                {
                    text = saved.Body;
                    files = saved.Attachments.Select(item => ComposerAttachment.FromQueue(store.QueuedFiles, item)).ToArray();
                    // Only restore a reference if its original response still exists in
                    // this conversation. Never persist or replay an excerpt by itself.
                    reply = RestoreComposerReplyReference(thread, saved.ReplyTurnId);
                    if (reply is null && saved.ReplyTurnId is not null)
                    {
                        var toolSource = ToolStepCitation.TryGetStorageSource(saved.ReplyTurnId, out _, out var activityId) &&
                            activityId is not null;
                        var notice = toolSource ? MissingActivityReplySourceFeedback : MissingReplySourceFeedback;
                        _missingRestoredComposerReplies[context] = notice;
                        AttachmentFeedback = UiText.T(notice);
                    }
                    else _missingRestoredComposerReplies.Remove(context);
                }
            }
            catch (DbException exception)
            {
                Trace.TraceWarning("Could not read the local composer draft: {0}", exception.ErrorCode);
            }
        }
        else if (ActiveThread is null && DraftProject is { } project && context == ProjectDraftId)
        {
            var saved = ReadProjectComposerDraft(project.Id);
            RememberProjectComposerRevision(project.Id, saved?.Revision);
            text = saved?.Body;
            if (saved is { } state && PersistentEngine is { } projectStore)
                files = state.Attachments.Select(item => ComposerAttachment.FromQueue(projectStore.QueuedFiles, item)).ToArray();
        }
        SetComposerDraftFields(text ?? "", reply, persist: false, files: files);
        ShowMissingComposerAttachments();
    }

    private void ShowMissingComposerAttachments()
    {
        if (InspectAttachmentFeedback(Attachments, forSend: false) is { } feedback)
            AttachmentFeedback = feedback;
    }

    private static string? InspectAttachmentFeedback(IEnumerable<ComposerAttachment> files, bool forSend) =>
        AttachmentSnapshotFeedback(files.Select(file => file.SnapshotStatus)
            .FirstOrDefault(status => status != AttachmentSnapshotStatus.Available), forSend);

    private static string? AttachmentSnapshotFeedback(AttachmentSnapshotStatus status, bool forSend) =>
        (status, forSend) switch
        {
            (AttachmentSnapshotStatus.Unavailable, true) => UiText.T("本机附件副本不可用，请重新添加；没有发送。"),
            (AttachmentSnapshotStatus.Corrupt, true) => UiText.T("本机附件副本未通过完整性校验，请重新添加；没有发送。"),
            (AttachmentSnapshotStatus.Unavailable, false) => UiText.T("草稿附件的本机副本不可用，请重新添加。"),
            (AttachmentSnapshotStatus.Corrupt, false) => UiText.T("草稿附件的本机副本已损坏，请重新添加。"),
            _ => null
        };

    private (string Body, string Revision, IReadOnlyList<ComposerQueueAttachment> Attachments)? ReadProjectComposerDraft(string projectId)
    {
        try { return PersistentEngine?.ReadProjectComposerDraft(projectId); }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not read the local project composer draft: {0}", exception.ErrorCode);
            return null;
        }
    }

    private void RememberProjectComposerRevision(string projectId, string? revision)
    {
        if (revision is null)
        {
            _projectComposerDraftRevisions.Remove(projectId);
            ForgetCenteredDraftWorkspace(projectId);
        }
        else _projectComposerDraftRevisions[projectId] = revision;
    }

    private bool HasProjectComposerDraft(ProjectOption project)
    {
        if (ActiveThread is null && DraftProject == project)
            return ComposerText.Length > 0 || Attachments.Count > 0 || ReplyDraft is not null;
        var context = ProjectDraftKey(project.Id);
        if (_drafts.TryGetValue(context, out var text))
            return text.Length > 0 || _draftAttachments.GetValueOrDefault(context) is { Length: > 0 } ||
                _replyDrafts.ContainsKey(context);
        return ReadProjectComposerDraft(project.Id) is { } saved &&
            (saved.Body.Length > 0 || saved.Attachments.Count > 0);
    }

    private ProjectComposerDraftSnapshot? CaptureProjectComposerDraft(ProjectOption project)
    {
        if (DraftProject != project || ProjectDraftId is not { } context) return null;
        FlushComposerTextDraft();
        return new(project.Id, context, ComposerText, _projectComposerDraftRevisions.GetValueOrDefault(project.Id));
    }

    private bool IsSameProjectComposerRevision(ProjectComposerDraftSnapshot? draft) =>
        draft is null || _projectComposerDraftRevisions.GetValueOrDefault(draft.ProjectId) == draft.Revision;

    private void ConsumeProjectComposerDraft(ProjectComposerDraftSnapshot? draft, ComposerSubmission submission)
    {
        if (draft is null || !IsSameProjectComposerRevision(draft) ||
            !_drafts.TryGetValue(draft.Context, out var saved) || saved != draft.Text ||
            !(_draftAttachments.GetValueOrDefault(draft.Context) ?? []).SequenceEqual(submission.Attachments) ||
            _replyDrafts.GetValueOrDefault(draft.Context) != submission.ReplyTo) return;

        _drafts.Remove(draft.Context);
        _draftAttachments.Remove(draft.Context);
        _replyDrafts.Remove(draft.Context);
        if (draft.Revision is not { } revision) return;
        RememberProjectComposerRevision(draft.ProjectId, null);
        try
        {
            var files = submission.Attachments.Select(file => file.QueueSnapshot).OfType<ComposerQueueAttachment>().ToArray();
            PersistentEngine?.ConsumeProjectComposerDraft(draft.ProjectId, draft.Text, revision, files);
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not clear the submitted project composer draft: {0}", exception.ErrorCode);
        }
    }

    private void SetComposerDraftFields(string text, TurnReplyReference? reply, bool persist = true, IReadOnlyList<ComposerAttachment>? files = null)
    {
        _restoringComposerTextDraft = true;
        try
        {
            ComposerText = text;
            ReplyDraft = reply;
            if (files is not null)
            {
                Attachments.Clear();
                foreach (var attachment in files) Attachments.Add(attachment);
            }
        }
        finally
        {
            _restoringComposerTextDraft = false;
        }
        if (persist) SaveComposerDraftFields(persistImmediately: true);
    }

    private ComposerQueueAttachment[] CachedDraftAttachments() => Attachments
        .Select(file => file.QueueSnapshot).OfType<ComposerQueueAttachment>().ToArray();

    private void ClearComposerDraftFields(bool persist = true)
    {
        InvalidateComposerVoice();
        CancelComposerDraftOperations(ComposerContextId);
        SetComposerDraftFields("", null, persist: persist, files: []);
    }
}
