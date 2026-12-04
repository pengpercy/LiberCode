using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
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
    private ComposerDraftWriteGuard? _pendingComposerStashGuard;
    private bool _pendingComposerStashWriteGuarded;
    private readonly Dictionary<string, string> _projectComposerDraftRevisions = new(StringComparer.Ordinal);
    private sealed record ProjectComposerDraftSnapshot(string ProjectId, string Context, string Text, string? Revision);
    private bool _restoringComposerTextDraft;

    partial void OnComposerTextChanged(string value)
    {
        if (_applyingComposerHistory) return;
        _composerHistoryPosition = null;
        SaveComposerDraftFields(persistImmediately: value.Length == 0);
    }

    partial void OnReplyDraftChanged(TurnReplyReference? value) => AdoptComposerDraftMetadataChange();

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
            if (!persistImmediately && (_pendingComposerTextDraft is not { IsProject: false } pending ||
                pending.Id != thread.ThreadId))
            {
                // If the stash shortcut flushes this debounce, it may update only
                // the committed draft that existed when this local edit started.
                _pendingComposerStashGuard = null;
                _pendingComposerStashWriteGuarded = false;
                try { _pendingComposerStashGuard = PersistentEngine.ReadComposerDraftWriteGuard(thread.ThreadId); }
                catch (DbException) { }
            }
            var replyTurnId = ReplyDraft is { } reply && reply.ThreadId == thread.ThreadId ? reply.TurnId : null;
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
        var stashGuarded = _pendingComposerStashWriteGuarded;
        var stashBaseline = _pendingComposerStashGuard;
        _pendingComposerStashGuard = null;
        _pendingComposerStashWriteGuarded = false;
        ComposerDraftWriteGuard? guard = null;
        try
        {
            if (draft.IsProject)
            {
                var revision = store.WriteProjectComposerDraft(draft.Id, draft.Text,
                    _projectComposerDraftRevisions.GetValueOrDefault(draft.Id), draft.Files);
                RememberProjectComposerRevision(draft.Id, revision);
            }
            else if (stashGuarded)
            {
                // A failed stash still leaves an ordinary draft save pending,
                // including at shutdown, but never replaces a competing edit.
                guard = stashBaseline;
                if (guard is not null)
                    store.TryRetryComposerDraftWrite(draft.Id, guard, draft.Text, draft.ReplyTurnId, draft.Files);
            }
            else
            {
                guard = store.ReadComposerDraftWriteGuard(draft.Id);
                store.WriteComposerDraft(draft.Id, draft.Text, draft.ReplyTurnId, draft.Files);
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

        _pendingComposerStashWriteGuarded = true;
        expected = _pendingComposerStashGuard;
        return expected is not null;
    }

    private void ClearPendingStashEdit(string threadId)
    {
        if (_pendingComposerTextDraft is not { IsProject: false } draft || draft.Id != threadId)
            return;
        _composerTextDraftTimer?.Stop();
        _pendingComposerTextDraft = null;
        _pendingComposerStashGuard = null;
        _pendingComposerStashWriteGuarded = false;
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
            else if (store.TryAppendProjectComposerDraftAttachment(project.Id, descriptor) is { } revision)
                RememberProjectComposerRevision(project.Id, revision);
        }
        catch (DbException exception)
        {
            Trace.TraceWarning("Could not save a background composer attachment: {0}", exception.ErrorCode);
        }
    }

    private async Task<bool> VerifyComposerAttachmentsBeforeSendAsync(ComposerSubmission submission)
    {
        var context = ComposerContextId;
        var text = ComposerText;
        _savingComposerQueue = true;
        try
        {
            foreach (var file in submission.Attachments)
                if (AttachmentSnapshotFeedback(await file.VerifySnapshotAsync(_hostLifetime.Token), forSend: true) is { } feedback)
                {
                    if (ComposerContextId == context)
                        AttachmentFeedback = feedback;
                    return false;
                }
            if (_hostLifetime.IsCancellationRequested || ComposerContextId != context) return false;
            if (ComposerText == text && ReplyDraft == submission.ReplyTo && Attachments.SequenceEqual(submission.Attachments))
                return true;
            AttachmentFeedback = UiText.T("验证附件时输入有改动，请再发送一次。");
            return false;
        }
        catch (OperationCanceledException) when (_hostLifetime.IsCancellationRequested) { return false; }
        finally { _savingComposerQueue = false; }
    }

    private void RestoreComposerDraftFields(string? context)
    {
        if (context is null)
        {
            SetComposerDraftFields("", null, persist: false, files: []);
            return;
        }

        if (_drafts.TryGetValue(context, out var text))
        {
            SetComposerDraftFields(text, _replyDrafts.GetValueOrDefault(context), persist: false,
                files: _draftAttachments.GetValueOrDefault(context) ?? []);
            _draftAttachments.Remove(context);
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
                    if (saved.ReplyTurnId is { } turnId && thread.Turns.FirstOrDefault(turn => turn.TurnId == turnId) is { } turn)
                        reply = CreateComposerReplyReference(thread.ThreadId, new ChatTurnViewModel(turn));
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
        if (revision is null) _projectComposerDraftRevisions.Remove(projectId);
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

    private void ClearComposerDraftFields() => SetComposerDraftFields("", null, files: []);
}
