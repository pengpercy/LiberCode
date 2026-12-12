using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal Func<ThreadRecord, Task<bool>>? ConfirmComposerSideChat { get; set; }

    private async Task SendLocalSideChatAsync(string original, string prompt)
    {
        if (PersistentEngine is not { } store || ActiveThread is not { } parent ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            _archivedThreads.Contains(parent.ThreadId) || ConfirmComposerSideChat is not { } confirm ||
            ReplyDraft is not null)
        {
            AttachmentFeedback = UiText.T("无法从此草稿启动本机侧聊。原草稿已保留。");
            return;
        }
        if (parent.LocalSideChatParentId is not null)
        {
            AttachmentFeedback = UiText.T("侧聊不能再启动侧聊。原草稿已保留。");
            return;
        }
        if (_delegations.FindByChild(parent.ThreadId) is not null)
        {
            AttachmentFeedback = UiText.T("已委派的子会话不能启动侧聊。原草稿已保留。");
            return;
        }
        if (_unavailablePickerModel is not null || CurrentSelection() is not { } selection ||
            SelectedProvider?.Configuration?.RemoteHost is { Length: > 0 })
        {
            AttachmentFeedback = UiText.T("当前模型无法用于本机侧聊。原草稿已保留。");
            return;
        }
        if (IsProjectProviderDisabled(project.Id, selection.InstanceId))
        {
            AttachmentFeedback = ProjectProviderDisabledFeedback(selection.InstanceId);
            return;
        }
        using var operation = TryBeginComposerQueueOperation();
        if (operation is null) return;
        var visit = _composerDraftVisit;
        if (SnapshotComposer(prompt, selection) is not { } snapshot) return;
        var submission = snapshot with
        {
            FreshContextRequested = true,
            SuppressAutomaticContinuation = true,
            SuppressAutomaticWorkspaceRestore = true
        };
        if (!ValidateExpandedTerminalDraftSubmission(prompt, submission)) return;
        bool StillOwned() => !operation.Token.IsCancellationRequested &&
            ActiveThread?.ThreadId == parent.ThreadId && CurrentProject == project && !project.IsArchived && !project.IsRemote &&
            !_archivedThreads.Contains(parent.ThreadId) && _composerDraftVisit == visit && ComposerText == original &&
            ReplyDraft is null && Attachments.SequenceEqual(submission.Attachments) && CurrentSelection() == selection &&
            ActiveRuntimeMode == submission.RuntimeCeiling &&
            (IsPlanMode ? InteractionMode.Plan : InteractionMode.Default) == submission.InteractionCeiling;
        if (string.IsNullOrWhiteSpace(prompt) && submission.Attachments.Count == 0 ||
            !ComposerSubmissionValidator.ValidateProviderTurn(prompt, null).CanDispatch ||
            ValidateAttachments(submission.Attachments, selection) is { })
        {
            AttachmentFeedback = UiText.T("当前侧聊内容或附件不能发送，原草稿已保留。");
            return;
        }
        try
        {
            // This draft stays visible and durable throughout preparation and sending.
            FlushComposerTextDraft();
            if (!await confirm(parent) || !StillOwned()) return;
            if (submission.Attachments.Any(file => file.QueueSnapshot is not null) &&
                !await VerifyComposerAttachmentsBeforeSendAsync(submission, operation.Token)) return;
            if (!StillOwned() || ComposerImportInProgress()) return;
            if (IsProjectProviderDisabled(project.Id, selection.InstanceId))
            {
                AttachmentFeedback = ProjectProviderDisabledFeedback(selection.InstanceId);
                return;
            }
            var child = store.CreateLocalSideChat(parent.ThreadId, project.Id,
                ThreadTitlePresentation.FromPrompt(prompt, UiText.T("侧聊")), selection,
                submission.RuntimeCeiling ?? parent.RuntimeMode, submission.InteractionCeiling ?? parent.InteractionMode);
            if (child is null)
            {
                AttachmentFeedback = UiText.T("此会话或其权限已经变更。请重新确认，原草稿已保留。");
                return;
            }
            if (_threadUiStates.TryGetValue(parent.ThreadId, out var sourceState))
                _threadUiStates[child.ThreadId] = new(false, false, false, null, true, null, sourceState.Branch, sourceState.WorktreePath);
            Threads.Add(child);
            UpdateThreadRows();
            SelectSideThread(child);
            SelectInspectorTab("Side Thread");
            var result = await RunProviderTurnsAsync(child, submission, [selection]);
            if (!StillOwned()) return;
            if (result == ThreadStatus.Completed)
            {
                ClearComposer();
                ComposerDispatchAccepted?.Invoke();
            }
            else AttachmentFeedback = UiText.T("侧聊未完成。原草稿及附件已保留。");
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            if (StillOwned()) AttachmentFeedback = UiText.T("侧聊未完成。原草稿及附件已保留。");
        }
    }
}
