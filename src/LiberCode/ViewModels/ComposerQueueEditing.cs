using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private (string ThreadId, QueuedPrompt Prompt)? _queueEdit;
    [ObservableProperty] private string _queuedEditText = "";
    public bool IsEditingQueuedPrompt => _queueEdit is { } edit && ActiveThread?.ThreadId == edit.ThreadId;
    public string QueueHeaderLabel => TimelineWorkText.Format("排队消息（{0}）", QueuedPrompts.Count);

    private void OpenQueuedPromptEditor(string threadId, QueuedPrompt prompt)
    {
        _queueEdit = (threadId, prompt);
        QueuedEditText = prompt.Text;
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void CancelQueuedPromptEdit()
    {
        _queueEdit = null;
        QueuedEditText = "";
        OnPropertyChanged(nameof(IsEditingQueuedPrompt));
    }

    [RelayCommand]
    private void SaveQueuedPromptEdit()
    {
        if (!IsEditingQueuedPrompt || _queueEdit is not { } edit || _savingComposerQueue) return;
        var index = QueuedPrompts.IndexOf(edit.Prompt);
        if (index < 0)
        {
            CancelQueuedPromptEdit();
            AttachmentFeedback = UiText.T("排队消息已变更，未保存编辑。");
            return;
        }
        var text = ComposerSlashCommands.TextForSubmission(QueuedEditText);
        if (string.IsNullOrWhiteSpace(text) && edit.Prompt.Submission.Attachments.Count == 0 ||
            !ComposerSubmissionValidator.ValidateProviderTurn(text, edit.Prompt.Submission.ReplyTo).CanDispatch)
        {
            AttachmentFeedback = UiText.T("请检查排队消息内容或长度，编辑尚未保存。");
            return;
        }
        if (PersistentEngine is { } store &&
            !SaveComposerQueueChange(() => store.TryEditComposerPromptText(ToStoredPrompt(edit.ThreadId, edit.Prompt), text)))
        {
            AttachmentFeedback = UiText.T("排队消息已变更，未保存编辑。");
            return;
        }
        var reviewCommand = StoredComposerPrompt.RequiresCommandReview(text);
        QueuedPrompts[index] = edit.Prompt with
        {
            // Text changes can't grant a new provider action or change model, identity or ceilings.
            Submission = edit.Prompt.Submission with { Text = text, Actions = [] },
            NeedsContentReview = reviewCommand
        };
        CancelQueuedPromptEdit();
        AttachmentFeedback = "";
        NotifyQueue();
    }

    [RelayCommand]
    private void DemoteQueuedPrompt(QueuedPrompt prompt)
    {
        var index = QueuedPrompts.IndexOf(prompt);
        if (index < 0 || index >= QueuedPrompts.Count - 1 || ActiveThread is not { } thread) return;
        var order = QueuedPrompts.ToList();
        order.RemoveAt(index);
        order.Insert(index + 1, prompt);
        if (!PersistQueueMove(thread.ThreadId, order)) return;
        QueuedPrompts.Move(index, index + 1);
    }

    private void RefreshQueuedPromptEditor()
    {
        if (_queueEdit is { } edit && (ActiveThread?.ThreadId != edit.ThreadId || !QueuedPrompts.Contains(edit.Prompt)))
            CancelQueuedPromptEdit();
        OnPropertyChanged(nameof(QueueHeaderLabel));
    }
}
