using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool CanOwnDraftReview(ThreadRecord thread) => CanWriteMainConversation &&
        !IsBrowsingComposerHistory && !IsEditingQueuedPrompt && !IsSavingCurrentComposerQueue &&
        !ComposerImportInProgress() && !_archivedThreads.Contains(thread.ThreadId) &&
        _delegations.FindByChild(thread.ThreadId) is null && thread.LocalSideChatParentId is null;

    private string ReviewScope(GitSelectiveStageOffer offer, DiffHunkRow row) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
            new[] { CurrentProject!.Id, offer.Checkout, offer.RelativePath, row.Header, row.Text })))).ToLowerInvariant();

    private void RefreshScopedReviewNotes(GitSelectiveStageOffer offer, DiffHunkPanel panel)
    {
        if (PersistentEngine is not { } store || ActiveThread is not { } thread || !CanOwnDraftReview(thread)) return;
        try
        {
            var current = store.ReadReviewDraftReferences(thread.ThreadId)
                .Where(note => ComposerText.Contains(note.Marker, StringComparison.Ordinal))
                .ToDictionary(note => note.ScopeKey, StringComparer.Ordinal);
            foreach (var row in panel.Rows)
                row.StoredReview = current.GetValueOrDefault(ReviewScope(offer, row));
        }
        catch (DbException) { /* Never expose another owner's retained presentation on read failure. */ }
    }

    [RelayCommand]
    private void EditDiffHunkReview(DiffHunkRow? row)
    {
        if (row is not { IsReviewOpen: false, StoredReview: { } previous } ||
            PersistentEngine is not { } store || IsDiffHunkBusy ||
            ActiveThread is not { } thread || !CanOwnDraftReview(thread) ||
            _diffHunkLifetime is not { } owner || _diffHunkOffer is not { } offer ||
            InspectorHunks?.Rows.Contains(row) != true ||
            !OwnsDiffHunks(owner, offer.Checkout, _workspaceRequest)) return;
        try
        {
            var fresh = store.ReadReviewDraftReferences(thread.ThreadId).SingleOrDefault(note =>
                note.Id == previous.Id && note.ScopeKey == ReviewScope(offer, row) &&
                ComposerText.Contains(note.Marker, StringComparison.Ordinal));
            if (fresh is null)
            {
                row.StoredReview = null;
                return;
            }
            row.StoredReview = fresh;
            row.Note = fresh.Note;
            row.IsReviewOpen = true;
        }
        catch (DbException) { ReviewEditNotSaved(); }
    }

    private bool TrySaveNoteOnCurrentDraft(SqliteOrchestrationEngine store, ThreadRecord owner,
        GitSelectiveStageOffer offer, DiffHunkRow row, string note)
    {
        if (!CanOwnDraftReview(owner) || ComposerContextId != owner.ThreadId) return false;
        var original = ComposerText;
        var existing = row.StoredReview;
        var scope = ReviewScope(offer, row);
        var body = original;
        ComposerReviewDraftReference reference;
        if (existing is { } previous)
        {
            if (previous.ScopeKey != scope || !original.Contains(previous.Marker, StringComparison.Ordinal)) return false;
            reference = previous with { Note = note.Trim() };
        }
        else
        {
            var id = Guid.NewGuid().ToString("N");
            var label = ComposerContextPresentation.SanitizeLabel(System.IO.Path.GetFileName(offer.RelativePath), "diff");
            var line = ReviewTargetLine(row.Header);
            var marker = FormattableString.Invariant($"[{label} L{line}](t3-context://v1/review-comment/review-comment_{id})");
            var needsSpace = original.Length != 0 && !char.IsWhiteSpace(original[^1]);
            body = original + (needsSpace ? " " : "") + marker + " ";
            reference = new(id, scope, marker, offer.RelativePath, row.Header, note.Trim(),
                ComposerContextPresentation.GraphemePrefix(row.Text, 16_384), needsSpace, 0);
        }

        try
        {
            var input = CaptureReviewDraftInput(store, owner.ThreadId, original);
            if (input is not { } snapshot || !store.TrySaveReviewDraftReference(owner.ThreadId, snapshot.Guard, body,
                    reference, existing?.Revision, snapshot.Reply, snapshot.Files, snapshot.PendingBody)) return false;
            ApplyReviewDraftBody(owner.ThreadId, body);
            row.StoredReview = reference with { Revision = (existing?.Revision ?? 0) + 1 };
            return true;
        }
        catch (DbException) { return false; }
    }

    [RelayCommand]
    private async Task RemoveDiffHunkReview(DiffHunkRow? row)
    {
        if (row is not { IsReviewOpen: false, StoredReview: { } note } || PersistentEngine is not { } store ||
            IsDiffHunkBusy || ActiveThread is not { } thread || !CanOwnDraftReview(thread) ||
            _diffHunkLifetime is not { } owner || _diffHunkOffer is not { } offer ||
            InspectorHunks?.Rows.Contains(row) != true) return;
        var request = _workspaceRequest;
        var visit = _composerDraftVisit;
        if (!OwnsDiffHunks(owner, offer.Checkout, request) || note.ScopeKey != ReviewScope(offer, row)) return;
        IsDiffHunkBusy = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var current = await Task.Run(() => _selectiveStage.IsCurrentAsync(offer, deadline.Token), deadline.Token);
            if (!OwnsDiffHunks(owner, offer.Checkout, request) || _composerDraftVisit != visit ||
                ComposerContextId != thread.ThreadId || !CanOwnDraftReview(thread) || row.StoredReview != note) return;
            if (!current)
            {
                DiffHunkFeedback = UiText.T("改动已变化，请重新打开片段。");
                return;
            }

            var original = ComposerText;
            var body = SqliteOrchestrationEngine.RemoveReviewDraftMarker(original, note);
            var input = CaptureReviewDraftInput(store, thread.ThreadId, original);
            if (body is null || input is not { } snapshot ||
                !store.TryRemoveReviewDraftReference(thread.ThreadId, snapshot.Guard, body, note.Id, note.Revision,
                    snapshot.Reply, snapshot.Files, snapshot.PendingBody))
            {
                ReviewEditNotSaved();
                return;
            }
            ApplyReviewDraftBody(thread.ThreadId, body);
            row.StoredReview = null;
            row.Note = "";
            if (InspectorHunks is { } panel) RefreshScopedReviewNotes(offer, panel);
            DiffHunkFeedback = ReviewActionText("已从草稿移除备注。", "Removed the review note from the draft.");
        }
        catch (OperationCanceledException)
        {
            if (OwnsDiffHunks(owner, offer.Checkout, request)) ReviewEditNotSaved();
        }
        catch (DbException) { ReviewEditNotSaved(); }
        finally
        {
            if (ReferenceEquals(_diffHunkLifetime, owner)) IsDiffHunkBusy = false;
        }
    }

    private (ComposerDraftWriteGuard Guard, string? Reply, ComposerQueueAttachment[] Files, string? PendingBody)?
        CaptureReviewDraftInput(SqliteOrchestrationEngine store, string owner, string original)
    {
        var reply = OwnedReplyTurn(owner);
        var files = CachedDraftAttachments();
        if (files.Length != Attachments.Count) return null;
        if (_pendingComposerTextDraft is { IsProject: false } pending && pending.Id == owner)
        {
            if (_pendingComposerDraftGuard is not { } expected || pending.Text != original ||
                pending.ReplyTurnId != reply || !pending.Files.SequenceEqual(files)) return null;
            return (expected, reply, files, original);
        }
        if (_composerTextDraftRetries.TryGetValue(owner, out var retry))
        {
            if (retry.Text != original || retry.ReplyTurnId != reply || !retry.Files.SequenceEqual(files)) return null;
            return (retry.Guard, reply, files, original);
        }
        var guard = store.ReadComposerDraftWriteGuard(owner);
        return (guard.Body ?? "") == original ? (guard, reply, files, null) : null;
    }

    private string? OwnedReplyTurn(string owner) => ReplyDraft is { } reply && reply.ThreadId == owner
        ? ToolStepCitation.StorageKey(reply) : null;

    private void ApplyReviewDraftBody(string owner, string body)
    {
        ClearPendingStashEdit(owner);
        _composerTextDraftRetries.Remove(owner);
        SetComposerDraftFields(body, ReplyDraft, persist: false);
    }

    private void ReviewEditNotSaved() =>
        DiffHunkFeedback = ReviewActionText("未保存备注，当前草稿及输入已保留。", "The note was not saved. Your draft and input were kept.");

    private static string ReviewActionText(string chinese, string english) => UiText.IsEnglish ? english : chinese;

    private static int ReviewTargetLine(string header)
    {
        var prefix = header.IndexOf(" +", StringComparison.Ordinal);
        if (prefix < 0) return 1;
        var digits = header.AsSpan(prefix + 2);
        var end = digits.IndexOfAny(',', ' ');
        return int.TryParse(end < 0 ? digits : digits[..end], NumberStyles.None, CultureInfo.InvariantCulture, out var line)
            && line > 0 ? line : 1;
    }
}
