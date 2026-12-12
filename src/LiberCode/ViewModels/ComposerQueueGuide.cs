using System.Data.Common;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private (string ThreadId, Guid PromptId)? _guidingQueueHead;

    private bool IsGuideReserved(QueuedPrompt prompt) =>
        _guidingQueueHead == (ActiveThread?.ThreadId, prompt.Id);

    // The queued chord owns a queue head even if the selected row or running
    // provider cannot send it. It must never fall through to the ordinary draft.
    internal bool TryGuideQueuedHeadShortcut(bool repeat)
    {
        if (ActiveThread is not { } thread || QueuedPrompts.FirstOrDefault() is not { } prompt) return false;
        if (!repeat && _guidingQueueHead is null && CanSteer && !IsStaticPreview && !IsSavingCurrentComposerQueue &&
            !ComposerImportInProgress() && !IsComposerMenuOpen && CanWriteMainConversation &&
            !prompt.RequiresManualStart && !prompt.NeedsReview && !prompt.NeedsContentReview &&
            prompt is { Submission: { ThreadDelivery: null, FreshContextRequested: false, ReplyTo: null, Attachments.Count: 0 } } &&
            !IsProjectProviderDisabled(thread.ProjectId, prompt.Selection.InstanceId) &&
            _queueEdit?.Prompt.Id != prompt.Id)
            _ = GuideQueuedHeadAsync(thread.ThreadId, prompt);
        return true;
    }

    private async Task GuideQueuedHeadAsync(string threadId, QueuedPrompt prompt)
    {
        if (!_queues.TryGetValue(threadId, out var queue)) return;
        var store = PersistentEngine;
        var expected = store is null ? null : prompt.Submission.ComposerQueueId is { } id
            ? ToStoredPrompt(threadId, prompt) with { Id = id } : null;
        if (store is not null && expected is null) return;
        var identity = (threadId, prompt.Id);
        _guidingQueueHead = identity;
        try
        {
            await DispatchNativeFollowUpAsync(prompt.Submission, prompt.Selection, () => false, Reserve, Complete, OwnsHead);
        }
        finally
        {
            if (_guidingQueueHead == identity) _guidingQueueHead = null;
        }

        bool OwnsHead() => _guidingQueueHead == identity && ActiveThread?.ThreadId == threadId &&
            ReferenceEquals(queue.FirstOrDefault(), prompt) && _queueEdit?.Prompt.Id != prompt.Id;

        bool Reserve()
        {
            if (!OwnsHead()) return false;
            if (store is null || expected is null) return true;
            try { return store.ClaimComposerPromptForGuide(expected) == ComposerQueueClaim.Claimed; }
            catch (DbException) { return false; }
        }

        void Complete(NativeSteerOutcome outcome, string turn)
        {
            var accepted = outcome is NativeSteerOutcome.Acknowledged or NativeSteerOutcome.AcceptedInSession;
            var settled = outcome != NativeSteerOutcome.OutcomeUnknown;
            if (settled && store is not null && expected is not null)
            {
                try { settled = store.FinishComposerPromptGuide(expected, accepted ? turn : null); }
                catch (DbException) { settled = false; }
            }
            if (queue.IndexOf(prompt) is var index && index >= 0)
            {
                if (settled && accepted) queue.RemoveAt(index);
                else if (!settled) queue[index] = prompt with { RequiresManualStart = true, NeedsReview = true };
            }
            if (ActiveThread?.ThreadId == threadId) NotifyQueue();
        }
    }
}
