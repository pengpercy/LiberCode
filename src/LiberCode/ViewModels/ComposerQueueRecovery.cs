using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RestoreComposerQueue()
    {
        if (PersistentEngine is not { } store) return;
        foreach (var row in store.ReadComposerQueue())
        {
            if (!_queues.TryGetValue(row.ThreadId, out var queue))
                _queues.Add(row.ThreadId, queue = []);
            var submission = new ComposerSubmission(row.Text, [], row.Selection.InstanceId, [],
                RuntimeCeiling: row.RuntimeCeiling, InteractionCeiling: row.InteractionCeiling, ComposerQueueId: row.Id);
            queue.Add(new QueuedPrompt(row.Id, row.Selection, submission)
            {
                RequiresManualStart = true,
                NeedsReview = row.Claimed
            });
        }
        NotifyQueue();
    }

    private static StoredComposerPrompt? ToStoredPrompt(string threadId, QueuedPrompt prompt) =>
        StoredComposerPrompt.SupportsPersistence(prompt.Text, prompt.Submission.Attachments.Count > 0,
            prompt.Submission.ReplyTo is not null)
        ? new(prompt.Id, threadId, prompt.Text, prompt.Selection, prompt.Submission.RuntimeCeiling,
            prompt.Submission.InteractionCeiling, DateTime.UtcNow.Ticks, prompt.NeedsReview)
        : null;

    private static QueuedPrompt MarkPersisted(QueuedPrompt prompt) =>
        prompt with { Submission = prompt.Submission with { ComposerQueueId = prompt.Id } };

    private bool TryEnqueueComposerPrompt(string threadId, QueuedPrompt prompt, bool promote)
    {
        if (PersistentEngine is { } store && ToStoredPrompt(threadId, prompt) is { } row)
        {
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
        try
        {
            if (change()) return true;
        }
        catch (DbException)
        {
            // Leave the input and the visible queue untouched if persistence failed.
        }
        AttachmentFeedback = UiText.T("无法保存队列更改，原内容未清空。");
        return false;
    }

    private bool TryClaimComposerQueueItem(string threadId, QueuedPrompt prompt, out bool deferred)
    {
        deferred = false;
        if (prompt.Submission.ComposerQueueId is not { } id || PersistentEngine is not { } store)
            return true;
        try { return store.TryClaimComposerPrompt(threadId, id); }
        catch (DbException)
        {
            AttachmentFeedback = UiText.T("无法确认排队消息的保存状态，暂未发送。");
            deferred = true;
            return false;
        }
    }
}
