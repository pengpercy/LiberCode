using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Sync;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record ReviewedConversationDraftAttachment(string SourceTitle, string TargetTitle,
        string FileName, string ReviewText);

    private sealed record ReviewedAttachmentOwner(string SourceRoot, string TargetRoot, string ProjectId,
        string ThreadId, string Context, long Visit);
    private sealed record PendingReviewedAttachment(ReviewedConversationDraftAttachment Review, ThreadRecord Source,
        ReviewedAttachmentOwner Owner, SqliteOrchestrationEngine Store, ComposerDraftWriteGuard Draft,
        ComposerQueueAttachment[] Files, string Text, TurnReplyReference? Reply);
    private PendingReviewedAttachment? _pendingReviewedAttachment;
    private bool _committingReviewedAttachment;

    internal bool CanReviewConversationDraftAttachment(ThreadRecord source) =>
        !_committingReviewedAttachment && CaptureReviewedAttachmentOwner(source) is not null;

    private ReviewedAttachmentOwner? CaptureReviewedAttachmentOwner(ThreadRecord source)
    {
        if (IsStaticPreview || IsImportedPreview || IsScheduledWorker || IsOrchestrationClosing ||
            _hostLifetime.IsCancellationRequested || !CanWriteMainConversation || PersistentEngine is null ||
            IsAttachmentImporting || IsEditingQueuedPrompt || IsBrowsingComposerHistory || IsComposerMediaActive ||
            IsSavingCurrentComposerQueue || HasProviderQuestion || HasPendingPreviewAction || _creatingThread ||
            IsActiveThreadSettling || IsActiveThreadStopping ||
            IsSettingsOpen || IsOverlayOpen || IsModelPickerOpen || _viewedAgentId is not null ||
            Attachments.Count >= ComposerAttachment.MaxCount ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ActiveThread is not { ImportedConversation: null, LocalSideChatParentId: null, IsSettled: false } target ||
            target.ProjectId != project.Id || target.ThreadId == source.ThreadId ||
            ComposerContextId is not { } context || context != target.ThreadId || !IsAvailableLocalThread(target) ||
            Threads.FirstOrDefault(t => t.ThreadId == source.ThreadId) is not
                { ImportedConversation: null, LocalSideChatParentId: null, Status: ThreadStatus.Completed } current ||
            current.ProjectId != project.Id || !IsAvailableLocalThread(current))
            return null;

        string? Worktree(ThreadRecord thread)
        {
            var root = _threadUiStates.GetValueOrDefault(thread.ThreadId)?.WorktreePath ?? project.Location;
            return !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root) &&
                !root.StartsWith("//", StringComparison.Ordinal) && !root.StartsWith(@"\\", StringComparison.Ordinal) &&
                Directory.Exists(root) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : null;
        }

        return Worktree(current) is { } sourceRoot && Worktree(target) is { } targetRoot
            ? new(sourceRoot, targetRoot, project.Id, target.ThreadId, context, ComposerDraftVisit) : null;
    }

    internal ReviewedConversationDraftAttachment? CaptureReviewedConversationDraftAttachment(ThreadRecord source)
    {
        _pendingReviewedAttachment = null;
        if (_committingReviewedAttachment || CaptureReviewedAttachmentOwner(source) is not { } owner ||
            PersistentEngine is not { } store || ActiveThread is not { } target ||
            _pendingComposerTextDraft is not null || _composerTextDraftRetries.ContainsKey(owner.ThreadId))
            return null;

        try
        {
            if (store.GetThread(source.ThreadId) is not { ImportedConversation: null, LocalSideChatParentId: null,
                    Status: ThreadStatus.Completed } saved || saved.ProjectId != owner.ProjectId ||
                saved.LastActivityAt is not { } updated || saved.Turns.Count == 0) return null;
            var attachment = ApprovedConversationAttachment.Create(ReadOnlyDevicePairing.LocalEnvironmentId,
                saved.ThreadId, saved.Title, updated,
                saved.Turns.Select(turn => new ApprovedConversationTurn(turn.UserMessage, turn.AssistantMarkdown)).ToArray());
            if (attachment is null) return null;

            var files = CachedDraftAttachments();
            var reply = ReplyDraft;
            var replyId = ToolStepCitation.StorageKey(reply);
            var text = ComposerText;
            if (files.Length != Attachments.Count || (reply is not null && reply.ThreadId != owner.ThreadId)) return null;
            var guard = store.ReadComposerDraftWriteGuard(owner.ThreadId);
            var persisted = store.ReadFullComposerDraftState(owner.ThreadId);
            if ((guard.Body ?? "") != text || guard.ReplyTurnId != replyId ||
                !(persisted?.Attachments ?? []).SequenceEqual(files) ||
                store.ReadComposerDraftWriteGuard(owner.ThreadId) != guard) return null;

            var review = new ReviewedConversationDraftAttachment(saved.Title, target.Title, attachment.FileName,
                Encoding.UTF8.GetString(attachment.Bytes));
            _pendingReviewedAttachment = new(review, saved, owner, store, guard, files, text, reply);
            return review;
        }
        catch (DbException) { return null; }
    }

    internal void DiscardReviewedConversationDraftAttachment(ReviewedConversationDraftAttachment review)
    {
        if (ReferenceEquals(_pendingReviewedAttachment?.Review, review)) _pendingReviewedAttachment = null;
    }

    internal async Task<bool> CommitReviewedConversationDraftAttachmentAsync(
        ReviewedConversationDraftAttachment review, CancellationToken cancellationToken, Func<bool>? dialogOwnsReview = null)
    {
        if (_committingReviewedAttachment || _pendingReviewedAttachment is not { } pending ||
            !ReferenceEquals(pending.Review, review)) return false;
        _pendingReviewedAttachment = null;
        _committingReviewedAttachment = true;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _hostLifetime.Token);
        var token = linked.Token;
        bool Current() => !token.IsCancellationRequested && dialogOwnsReview?.Invoke() != false &&
            ReferenceEquals(PersistentEngine, pending.Store) &&
            CaptureReviewedAttachmentOwner(pending.Source) == pending.Owner &&
            ActiveThread?.Title == review.TargetTitle &&
            _pendingComposerTextDraft is null && !_composerTextDraftRetries.ContainsKey(pending.Owner.ThreadId) &&
            ComposerText == pending.Text && ReplyDraft == pending.Reply &&
            Attachments.Count == pending.Files.Length && CachedDraftAttachments().SequenceEqual(pending.Files);

        try
        {
            if (!Current() || pending.Store.ReadComposerDraftWriteGuard(pending.Owner.ThreadId) != pending.Draft ||
                pending.Store.GetThread(pending.Source.ThreadId) is not { ImportedConversation: null,
                    LocalSideChatParentId: null, Status: ThreadStatus.Completed } fresh ||
                fresh.ProjectId != pending.Source.ProjectId || fresh.Title != pending.Source.Title ||
                fresh.LastActivityAt != pending.Source.LastActivityAt || fresh.Turns.Count != pending.Source.Turns.Count ||
                !fresh.Turns.Select(turn => (turn.UserMessage, turn.AssistantMarkdown))
                    .SequenceEqual(pending.Source.Turns.Select(turn => (turn.UserMessage, turn.AssistantMarkdown))))
                return false;
            // Decode the exact immutable text shown for approval, without re-rendering it.
            var bytes = Encoding.UTF8.GetBytes(review.ReviewText);
            var item = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), review.FileName,
                ApprovedConversationAttachment.MimeType, bytes.Length);
            if (pending.Files.Any(file => file.Hash == item.Hash && file.Name == item.Name)) return false;
            var files = pending.Store.QueuedFiles;
            using var source = new MemoryStream(bytes, writable: false);
            await files.SaveAsync(item, source, token);
            if (!Current() || await files.VerifyIntegrityAsync(item, token) != AttachmentSnapshotStatus.Available ||
                !Current())
                return false;
            // Core re-reads source projection & exact target draft in this one
            // transaction. A changed source/draft cannot acquire this snapshot.
            if (!pending.Store.TryAppendApprovedConversationAttachment(pending.Source,
                ReadOnlyDevicePairing.LocalEnvironmentId, pending.Owner.ProjectId, pending.Owner.ThreadId,
                pending.Draft, item)) return false;
            if (Current())
                SetComposerDraftFields(pending.Text, pending.Reply, persist: false,
                    files: [.. Attachments, ComposerAttachment.FromQueue(files, item)]);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
        finally { _committingReviewedAttachment = false; }
    }
}
