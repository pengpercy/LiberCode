using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record DraftPngTarget(SqliteOrchestrationEngine Store, string Context, long Visit, string Id,
        int Index, ComposerAttachment Original, ComposerQueueAttachment[] Files, string Body,
        ComposerDraftWriteGuard? ThreadGuard, string? ProjectRevision);

    internal DraftPngTarget? CaptureDraftPng(ComposerAttachment original)
    {
        if (!CanWriteMainConversation || IsStaticPreview || IsOrchestrationClosing || IsAttachmentImporting ||
            !original.IsImage || original.QueueSnapshot is not { MimeType: "image/png" } ||
            !original.SnapshotIsAvailable || PersistentEngine is not { } store || ComposerContextId is not { } context)
            return null;
        var index = Attachments.IndexOf(original);
        var files = CachedDraftAttachments();
        if (index < 0 || files.Length != Attachments.Count) return null;
        var visit = ComposerDraftVisit;
        var text = ComposerText;
        FlushComposerTextDraft();
        if (ComposerContextId != context || ComposerDraftVisit != visit || ComposerText != text ||
            !CachedDraftAttachments().SequenceEqual(files)) return null;
        try
        {
            if (ActiveThread is { ImportedConversation: null } thread && CurrentProject?.IsRemote != true)
            {
                var guard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                var saved = store.ReadFullComposerDraftState(thread.ThreadId);
                if (guard.Body != text || saved is not { } state || state.Body != text ||
                    !state.Attachments.SequenceEqual(files)) return null;
                return new(store, context, visit, thread.ThreadId, index, original, files, text, guard, null);
            }
            if (ActiveThread is null && DraftProject is { IsArchived: false, IsRemote: false } project &&
                store.ReadProjectComposerDraft(project.Id) is { } projectState && projectState.Body == text &&
                _projectComposerDraftRevisions.GetValueOrDefault(project.Id) == projectState.Revision &&
                projectState.Attachments.SequenceEqual(files))
                return new(store, context, visit, project.Id, index, original, files, text, null, projectState.Revision);
        }
        catch (DbException) { }
        return null;
    }

    internal bool OwnsDraftPng(DraftPngTarget target) =>
        !_hostLifetime.IsCancellationRequested && !IsOrchestrationClosing && CanWriteMainConversation &&
        ComposerContextId == target.Context && ComposerDraftVisit == target.Visit && ComposerText == target.Body &&
        ReferenceEquals(PersistentEngine, target.Store) && target.Index < Attachments.Count &&
        ReferenceEquals(Attachments[target.Index], target.Original) && Attachments.Count == target.Files.Length &&
        CachedDraftAttachments().SequenceEqual(target.Files);

    internal async Task<ComposerAttachment?> SaveDraftPngAsync(DraftPngTarget target, byte[] png, CancellationToken cancel)
    {
        if (!OwnsDraftPng(target) || IsAttachmentImporting || png.Length is <= 0 or > ComposerAttachment.MaxImageBytes ||
            target.Original.QueueSnapshot is not { } original) return null;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancel, _hostLifetime.Token);
        var token = lifetime.Token;
        using var pixels = new MemoryStream(png, writable: false);
        ComposerAttachment? temporary = null;
        try
        {
            if (!StillSaved()) return null;
            temporary = await Task.Run(() => ComposerAttachment.ReadAsync(target.Original.Name, pixels, token), token);
            token.ThrowIfCancellationRequested();
            if (!OwnsDraftPng(target) || IsAttachmentImporting || temporary.MimeType != "image/png" ||
                temporary.Matches(target.Original) ||
                Attachments.Where((_, index) => index != target.Index).Any(temporary.Matches) ||
                ExceedsImageBudget(Attachments.Where((_, index) => index != target.Index), temporary) ||
                !StillSaved()) return null;
            var source = temporary;
            // A tiny post-snapshot CAS race can leave a content hash unreferenced.
            // Never unlink it here: another draft/queue can already own identical
            // bytes. The normal referenced-hash sweep expires such cache objects.
            var replacement = await Task.Run(() => source.SnapshotForQueueAsync(target.Store.QueuedFiles, token), token);
            token.ThrowIfCancellationRequested();
            if (!OwnsDraftPng(target) || IsAttachmentImporting || _pendingComposerTextDraft is not null ||
                replacement.QueueSnapshot is not { } updated) return null;

            if (target.ThreadGuard is { } exact)
            {
                if (ActiveThread?.ThreadId != target.Id ||
                    !target.Store.TryReplaceComposerPngAttachment(target.Id, exact, target.Index, original, updated)) return null;
                _composerTextDraftRetries.Remove(target.Id);
            }
            else
            {
                if (ActiveThread is not null || DraftProject is not { IsArchived: false, IsRemote: false } project ||
                    project.Id != target.Id || target.ProjectRevision is not { } previous ||
                    _projectComposerDraftRevisions.GetValueOrDefault(target.Id) != previous) return null;
                var files = target.Files.ToArray();
                files[target.Index] = updated;
                var revision = target.Store.WriteProjectComposerDraft(target.Id, target.Body, previous, files);
                if (revision is null) return null;
                RememberProjectComposerRevision(target.Id, revision);
            }

            // Notify the real tray, but never schedule a second, less-specific write.
            _pendingSidebarPark = null;
            _restoringComposerTextDraft = true;
            try { Attachments[target.Index] = replacement; }
            finally { _restoringComposerTextDraft = false; }
            if (target.ThreadGuard is null) RefreshSidebarProjectDraftRows();
            return replacement;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or DbException)
        {
            return null;
        }
        finally { temporary?.DiscardTemporaryImport(); }

        bool StillSaved() => target.ThreadGuard is { } guard
            ? target.Store.ReadComposerDraftWriteGuard(target.Id) == guard
            : target.ProjectRevision is { } previous &&
                target.Store.ReadProjectComposerDraft(target.Id) is { } saved && saved.Revision == previous;
    }
}
