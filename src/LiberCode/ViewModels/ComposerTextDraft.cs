using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _composerTextDraftTimer;
    private (string ThreadId, string Text, string? ReplyTurnId, ComposerQueueAttachment[] Files)? _pendingComposerTextDraft;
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
        if (_restoringComposerTextDraft || PersistentEngine is null || ActiveThread is not { } thread)
            return;

        // Capture the owning thread at edit time, not when the callback runs.
        var replyTurnId = ReplyDraft is { } reply && reply.ThreadId == thread.ThreadId ? reply.TurnId : null;
        _pendingComposerTextDraft = (thread.ThreadId, ComposerText, replyTurnId, CachedDraftAttachments());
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
        try
        {
            store.WriteComposerDraft(draft.ThreadId, draft.Text, draft.ReplyTurnId, draft.Files);
        }
        catch (DbException exception)
        {
            // The live input remains available even if the local store is busy.
            Trace.TraceWarning("Could not save the local composer draft: {0}", exception.ErrorCode);
        }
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
        SetComposerDraftFields(text ?? "", reply, persist: false, files: files);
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
