using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool TryStageCodexAsyncChoice(CodexAsyncQuestionCard card, string choice)
    {
        if (IsStaticPreview || !CanWriteMainConversation || IsOrchestrationClosing || IsActiveThreadRunning ||
            IsActiveThreadSettling || IsOverlayOpen || IsModelPickerOpen || HasProviderQuestion || HasPendingPreviewAction ||
            IsEditingQueuedPrompt || IsSavingCurrentComposerQueue || ComposerImportInProgress() || IsMultiModel || HasFreshComposerContext ||
            PersistentEngine is not { } store || ActiveThread is not { ImportedConversation: null } thread ||
            _archivedThreads.Contains(thread.ThreadId) ||
            !ActiveTurns.Contains(card.Turn) || card.Turn.Record.IsInherited ||
            CurrentSelection() is not { Driver: ProviderDriverKind.Codex } selection ||
            !card.Item.Options.Contains(choice, StringComparer.Ordinal))
            return false;
        if (ComposerText.Length != 0 || Attachments.Count != 0 || ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("请先保存现有草稿，再加入答案。");
            return false;
        }
        try
        {
            if (card.Turn.Record.Execution is not { Status: ThreadStatus.Completed, NativeSessionConfirmed: true,
                    SessionScope: { Length: > 0 } scope } execution ||
                execution.Selection.Driver != selection.Driver || execution.Selection.InstanceId != selection.InstanceId ||
                execution.SessionId != card.Source.NativeThreadId || !ProviderSessionCheckpoint.IsNativeSessionId(execution.SessionId) ||
                CaptureThreadWorkspaceTarget(thread) is not { Host: null, Path: { } directory } ||
                IsProjectProviderDisabled(thread.ProjectId, selection.InstanceId))
                return false;
            var route = RequireExecutionRoute(thread, selection);
            var provider = ProjectProvider(route.Provider, route.Project, directory);
            if (!provider.IsAvailable || !provider.IsAuthenticated) return false;
            var secret = _providerSecrets.Read(provider.InstanceId);
            if (_providerSetup.CreateLaunch(provider, secret) is not { Remote: null } launch ||
                ProviderSessionScope(provider, launch, directory, secret) != scope)
                return false;
            var body = UiText.T("回答 Codex 的问题：") + "\n" + card.Item.Title + "\n" + choice;
            if (!store.TryStageCodexChoiceDraft(thread.ThreadId, card.Turn.Record.TurnId, selection.InstanceId,
                scope, card.Source, card.Item, choice, body))
            {
                AttachmentFeedback = UiText.T("请先保存现有草稿，再加入答案。");
                return false;
            }
            ClearPendingStashEdit(thread.ThreadId);
            _composerTextDraftRetries.Remove(thread.ThreadId);
            SetComposerDraftFields(body, null, persist: false);
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
            System.Data.Common.DbException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}
