using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RestoreComposerQueue()
    {
        if (PersistentEngine is not { } store) return;
        foreach (var row in store.ReadComposerQueue())
        {
            var thread = Threads.FirstOrDefault(item => item.ThreadId == row.ThreadId);
            if (thread is null) continue;
            if (!_queues.TryGetValue(row.ThreadId, out var queue))
                _queues.Add(row.ThreadId, queue = []);
            var files = (row.Attachments ?? []).Select(file => ComposerAttachment.FromQueue(store.QueuedFiles, file)).ToArray();
            var reply = RestoreComposerReplyReference(thread, row.ReplyTurnId);
            var submission = new ComposerSubmission(row.Text, files, row.Selection.InstanceId, [], ReplyTo: reply,
                RuntimeCeiling: row.RuntimeCeiling, InteractionCeiling: row.InteractionCeiling, ComposerQueueId: row.Id)
            { FreshContextRequested = row.FreshContext, RequiredLocalCheckout = row.RequiredLocalCheckout };
            queue.Add(new QueuedPrompt(row.Id, row.Selection, submission)
            {
                RequiresManualStart = true,
                NeedsReview = row.Claimed,
                NeedsContentReview = row.ReviewCommandOnRestart || StoredComposerPrompt.RequiresCommandReview(row.Text) ||
                    row.ReplyTurnId is not null && reply is null,
                SavedQueueOrder = row.QueueOrder,
                SavedQueueReplyKey = row.ReplyTurnId
            });
        }
        foreach (var queue in _queues.Values)
        {
            var ordered = queue.OrderBy(prompt => prompt.Submission.ThreadDelivery?.QueueOrder ?? prompt.SavedQueueOrder).ToArray();
            for (var index = 0; index < ordered.Length; index++)
                if (queue.IndexOf(ordered[index]) is var current && current != index)
                    queue.Move(current, index);
        }
        NotifyQueue();
        _ = SweepQueuedFilesAsync(store);
    }

    private static async Task SweepQueuedFilesAsync(SqliteOrchestrationEngine store)
    {
        try
        {
            // Do not touch recent unreferenced copies (e.g., a crash before commit).
            // A later startup can safely collect them outside the UI thread.
            await Task.Run(() => store.QueuedFiles.Sweep(store.ReadReferencedComposerFiles(), DateTimeOffset.UtcNow.AddDays(-1)));
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }

    private static StoredComposerPrompt ToStoredPrompt(string threadId, QueuedPrompt prompt) =>
        new(prompt.Id, threadId, prompt.Text, prompt.Selection, prompt.Submission.RuntimeCeiling,
            prompt.Submission.InteractionCeiling, DateTime.UtcNow.Ticks, prompt.NeedsReview,
            prompt.Submission.ReplyTo is { } reply && reply.ThreadId == threadId ? ToolStepCitation.StorageKey(reply) : null,
            prompt.Submission.Attachments.Select(item => item.QueueSnapshot).OfType<ComposerQueueAttachment>().ToArray(),
            StoredComposerPrompt.RequiresCommandReview(prompt.Text), FreshContext: prompt.Submission.FreshContextRequested)
        { RequiredLocalCheckout = prompt.Submission.RequiredLocalCheckout };

    private static QueuedPrompt MarkPersisted(QueuedPrompt prompt) =>
        prompt with { Submission = prompt.Submission with { ComposerQueueId = prompt.Id } };

    private async Task<ComposerSubmission?> SnapshotQueueSubmissionAsync(string threadId, ComposerSubmission submission, CancellationToken token)
    {
        if (PersistentEngine is not { } store || submission.Attachments.Count == 0)
            return submission;
        var text = ComposerText;
        var reply = ReplyDraft;
        var visit = _composerDraftVisit;
        try
        {
            var copies = new List<ComposerAttachment>(submission.Attachments.Count);
            foreach (var attachment in submission.Attachments)
                copies.Add(await attachment.SnapshotForQueueAsync(store.QueuedFiles, token));
            token.ThrowIfCancellationRequested();

            // UI remained usable while copying: never clear a changed draft or a
            // different conversation's editor when the original copy finishes.
            if (ActiveThread?.ThreadId != threadId || _composerDraftVisit != visit || ComposerText != text || ReplyDraft != reply ||
                !Attachments.SequenceEqual(submission.Attachments))
            {
                if (ActiveThread?.ThreadId == threadId && _composerDraftVisit == visit)
                    AttachmentFeedback = UiText.T("保存附件时输入有改动，请再发送一次。");
                return null;
            }
            return submission with { Attachments = copies };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested && ActiveThread?.ThreadId == threadId && _composerDraftVisit == visit)
                AttachmentFeedback = UiText.T("无法保存排队附件，原内容未清空。");
            return null;
        }
    }

    private bool TryEnqueueComposerPrompt(string threadId, QueuedPrompt prompt, bool promote)
    {
        if (PersistentEngine is { } store)
        {
            var row = ToStoredPrompt(threadId, prompt);
            if (row.Attachments!.Length != prompt.Submission.Attachments.Count)
            {
                AttachmentFeedback = UiText.T("无法保存排队附件，原内容未清空。");
                return false;
            }
            if (!SaveComposerQueueChange(() => store.TryQueueComposerPrompt(row, promote))) return false;
            prompt = MarkPersisted(prompt);
        }
        if (!_queues.TryGetValue(threadId, out var queue))
            _queues.Add(threadId, queue = []);
        if (promote) queue.Insert(0, prompt);
        else queue.Add(prompt);
        NotifyQueue();
        return true;
    }

    private bool SaveComposerQueueChange(Func<bool> change)
    {
        try { if (change()) return true; }
        catch (DbException) { }
        AttachmentFeedback = UiText.T("无法保存队列更改，原内容未清空。");
        return false;
    }

    private bool TryClaimComposerQueueItem(string threadId, QueuedPrompt prompt, out bool deferred, out bool claimedByAnotherWindow, out ThreadRecord? modelChanged)
    {
        deferred = false;
        claimedByAnotherWindow = false;
        modelChanged = null;
        if (!ValidateComposerReplyForSend(threadId, prompt.Submission.ReplyTo))
        {
            deferred = true;
            return false;
        }
        if (prompt.Submission.ComposerQueueId is not { } id || PersistentEngine is not { } store)
            return true;
        if (prompt.Submission.Attachments.Any(file => !file.SnapshotIsAvailable))
        {
            if (ActiveThread?.ThreadId == threadId)
                AttachmentFeedback = UiText.T("排队附件缺失或已损坏，请打开消息检查；没有发送。");
            deferred = true;
            return false;
        }
        try
        {
            var expected = ToStoredPrompt(threadId, prompt) with { Id = id };
            if (expected.ReplyTurnId is null && prompt.SavedQueueReplyKey is { } saved)
                expected = expected with { ReplyTurnId = saved };
            var claim = store.ClaimComposerPromptAndApplyStagedModel(expected, out modelChanged);
            claimedByAnotherWindow = claim == ComposerQueueClaim.StartedElsewhere;
            deferred = claim is ComposerQueueClaim.BlockedByPriorClaim or ComposerQueueClaim.BlockedByPriorPrompt or
                ComposerQueueClaim.ChangedSinceSnapshot or ComposerQueueClaim.OwnerArchived;
            if (claim == ComposerQueueClaim.OwnerArchived && ActiveThread?.ThreadId == threadId)
                AttachmentFeedback = UiText.T("会话已归档");
            if (claim == ComposerQueueClaim.ChangedSinceSnapshot && ActiveThread?.ThreadId == threadId)
                AttachmentFeedback = UiText.T("排队消息已在另一窗口更改，未发送此条消息。");
            if (claim == ComposerQueueClaim.BlockedByPriorPrompt && ActiveThread?.ThreadId == threadId)
                AttachmentFeedback = UiText.T("排队顺序已在另一窗口更改，未发送此条消息。");
            return claim == ComposerQueueClaim.Claimed;
        }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("无法确认排队消息的保存状态，暂未发送。");
            deferred = true;
            return false;
        }
    }

    private bool PersistQueueMove(string threadId, IEnumerable<QueuedPrompt> order) =>
        PersistentEngine is not { } store || SaveComposerQueueChange(() => store.ReorderComposerQueue(threadId, order
            .Where(prompt => prompt.Submission.ComposerQueueId is not null || prompt.Submission.ThreadDelivery is not null)
            .Select(prompt => new ComposerQueuePosition(prompt.Submission.ComposerQueueId, prompt.Submission.ThreadDelivery?.RunId)).ToArray()));
}
