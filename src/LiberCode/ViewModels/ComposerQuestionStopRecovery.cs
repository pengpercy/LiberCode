using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record QuestionStopDraft(string ThreadId, ProjectOption Project, long Visit,
        CancellationTokenSource Run, ComposerProviderQuestion Question, SqliteOrchestrationEngine Store,
        string Text, string Original, TurnReplyReference? Reply, ComposerAttachment[] Files,
        ComposerDraftWriteGuard? Guard);

    private readonly Dictionary<string, QuestionStopDraft> _questionStopDrafts = new(StringComparer.Ordinal);

    private void CaptureQuestionStopDraft(string threadId, CancellationTokenSource run)
    {
        if (IsStaticPreview || IsScheduledWorker || IsOrchestrationClosing || _hostLifetime.IsCancellationRequested ||
            IsViewingNativeAgent || !CanWriteMainConversation ||
            ActiveThread is not { LocalSideChatParentId: null, ImportedConversation: null } thread ||
            thread.ThreadId != threadId || _archivedThreads.Contains(threadId) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != thread.ProjectId ||
            PersistentEngine is not { } store || !OwnsProviderRun(threadId, run) ||
            ProviderQuestion is not { } question || !ReferenceEquals(question, _providerQuestions.GetValueOrDefault(threadId)) ||
            question.SnapshotUnsentPlainTextForStop() is not { } text) return;

        var visit = ComposerDraftVisit;
        var original = ComposerText;
        var reply = ReplyDraft;
        var files = Attachments.ToArray();
        ComposerDraftWriteGuard? guard = null;
        if (CanMergeQuestionStopIntoDraft(threadId))
        {
            // Read only: Stop must not write a draft before the exact run
            // really ends with an interrupted, unsubmitted local question.
            try
            {
                var visibleFiles = CachedDraftAttachments();
                var stored = store.ReadComposerDraftWriteGuard(threadId);
                if (visibleFiles.Length == files.Length &&
                    SqliteOrchestrationEngine.ComposerDraftWriteGuardMatchesVisible(stored, original,
                        OwnedReplyTurn(threadId), visibleFiles)) guard = stored;
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
        }
        _questionStopDrafts[threadId] = new(threadId, project, visit, run, question, store, text, original, reply, files, guard);
    }

    private bool CanMergeQuestionStopIntoDraft(string threadId) =>
        _pendingComposerTextDraft is null && !_composerTextDraftRetries.ContainsKey(threadId) &&
        !IsEditingQueuedPrompt && !IsBrowsingComposerHistory && !IsAttachmentImporting && !IsComposerMediaActive;

    private bool OwnsQuestionStopDraftEditor(QuestionStopDraft captured) =>
        ComposerDraftVisit == captured.Visit && ReferenceEquals(CurrentProject, captured.Project) &&
        ActiveThread is { LocalSideChatParentId: null, ImportedConversation: null } thread &&
        thread.ThreadId == captured.ThreadId && thread.ProjectId == captured.Project.Id &&
        CanWriteMainConversation && !IsViewingNativeAgent && ComposerText == captured.Original &&
        ReplyDraft == captured.Reply && Attachments.SequenceEqual(captured.Files) &&
        CanMergeQuestionStopIntoDraft(captured.ThreadId);

    private void FinishQuestionStopDraft(string id, CancellationTokenSource run, ThreadStatus status,
        ComposerProviderQuestion? clearedQuestion)
    {
        if (!_questionStopDrafts.TryGetValue(id, out var captured) || !ReferenceEquals(captured.Run, run)) return;
        _questionStopDrafts.Remove(id);
        if (status != ThreadStatus.Interrupted || !OwnsProviderRun(id, run) || !ReferenceEquals(captured.Question, clearedQuestion) ||
            !captured.Question.Request.IsClosedWithoutAcceptedAnswer || IsOrchestrationClosing || _hostLifetime.IsCancellationRequested ||
            !ReferenceEquals(PersistentEngine, captured.Store) || !Projects.Contains(captured.Project) ||
            captured.Project.IsRemote || captured.Project.IsArchived || _archivedThreads.Contains(id) ||
            !Threads.Any(thread => thread.ThreadId == id && thread.ProjectId == captured.Project.Id &&
                thread.LocalSideChatParentId is null && thread.ImportedConversation is null))
            return;

        var separator = captured.Original.Length == 0 ? "" : "\n\n";
        if (captured.Guard is { } exact && OwnsQuestionStopDraftEditor(captured) &&
            captured.Original.Length <= ComposerSubmissionValidator.ProviderTurnLimit - separator.Length - captured.Text.Length)
        {
            var body = captured.Original + separator + captured.Text;
            try
            {
                if (ComposerSubmissionValidator.ValidateProviderTurn(body, captured.Reply).CanDispatch &&
                    captured.Store.TryReplaceOwnedLocalMainComposerDraftBody(captured.Project.Id, id, exact, body))
                {
                    if (OwnsQuestionStopDraftEditor(captured))
                    {
                        _pendingSidebarPark = null;
                        SetComposerDraftFields(body, captured.Reply, persist: false);
                    }
                    return;
                }
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
        }

        // Never retry over a newer edit. Keep only the unsent text for a
        // later explicit recovery in the same conversation, without focus changes.
        RememberCanceledQuestionDraftText(captured.Project, id, captured.Text);
    }
}
