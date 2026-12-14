namespace LiberCode.ViewModels;

// The item stays immutable and remains the command parameter. Position, edit
// ownership and display-only attachment names never become persisted message data.
public sealed class QueuedPromptPresentation(QueuedPrompt prompt, int index, int count,
    QueuedPrompt? editing)
{
    public QueuedPrompt Prompt => prompt;
    public bool IsHead => index == 0;
    public bool CanMoveUp => index > 0;
    public bool CanMoveDown => index + 1 < count;
    public bool IsEditing => editing?.Id == prompt.Id;
    public bool ShowActions => !IsEditing;
    public bool HasAttachments => prompt.Submission.Attachments.Count > 0;
    public bool HasBody => prompt.Text.Length > 0;
    public bool ShowStatus => prompt.NeedsReview || prompt.NeedsContentReview || prompt.RequiresManualStart ||
        prompt.Submission.FreshContextRequested || !prompt.CanEdit;
    public string PositionLabel => TimelineWorkText.Format("第 {0} 条排队消息，共 {1} 条，未发送", index + 1, count);
    public string EditTip => prompt.NeedsReview || prompt.NeedsContentReview ? prompt.QueueEditButtonLabel :
        editing is not null ? UiText.T("请先结束当前排队消息的编辑") :
        index + 1 == count && prompt.CanEdit
            ? TimelineWorkText.Format("在输入框中编辑 ({0})", OperatingSystem.IsMacOS() ? "⌥Up" : "Alt+Up")
            : UiText.T("在输入框中编辑");

    // QueuePreviewText falls back to raw file names when there is no body.
    // Use only sanitized display names instead; never materialize a preview or read a snapshot.
    public string Body => HasBody ? prompt.QueuePreviewText : "";
    public string AttachmentNames => string.Join("、", prompt.Submission.Attachments.Select(file => file.DisplayName));
}

public sealed partial class MainWindowViewModel
{
    private const int QueueVisibleRows = 3;
    private string? _queuePresentationOwner;
    private bool _lastQueueShift;

    public bool CanExpandQueue => QueuedPrompts.Count > QueueVisibleRows && !IsEditingQueuedPrompt;
    public string QueueDisclosureLabel => IsQueueExpanded ? UiText.T("收起") :
        TimelineWorkText.Format("显示全部 {0} 条排队消息", QueuedPrompts.Count);

    public IReadOnlyList<QueuedPromptPresentation> VisibleQueuedPrompts
    {
        get
        {
            var queue = QueuedPrompts;
            var count = CanExpandQueue && !IsQueueExpanded ? QueueVisibleRows - 1 : queue.Count;
            return queue.Take(count).Select((prompt, index) =>
                new QueuedPromptPresentation(prompt, index, queue.Count, EditingQueuedPrompt)).ToArray();
        }
    }

    partial void OnIsQueueExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(VisibleQueuedPrompts));
        OnPropertyChanged(nameof(QueueDisclosureLabel));
    }

    private void NotifyQueueProjection()
    {
        if (_queuePresentationOwner != ActiveThread?.ThreadId)
        {
            _queuePresentationOwner = ActiveThread?.ThreadId;
            IsQueueExpanded = false;
        }
        OnPropertyChanged(nameof(CanExpandQueue));
        OnPropertyChanged(nameof(VisibleQueuedPrompts));
        OnPropertyChanged(nameof(QueueDisclosureLabel));
        NotifyQueueShortcut();
    }

    // On non-Mac keyboards Ctrl+Enter already submits an occupied main draft.
    // In that case, advertise the existing unambiguous queue shortcut instead.
    public bool QueueUsesShift => IsEditingQueuedPrompt || !OperatingSystem.IsMacOS() &&
        (!string.IsNullOrWhiteSpace(ComposerText) || Attachments.Count != 0 || ReplyDraft is not null);
    public string QueuePrimaryKey => OperatingSystem.IsMacOS() ? QueueUsesShift ? "⌘" : "⌃" : "Ctrl";
    public string QueueHeadSendTip => TimelineWorkText.Format("发送到当前轮次 ({0})",
        OperatingSystem.IsMacOS() ? QueueUsesShift ? "⌘⇧↵" : "⌃↵" : QueueUsesShift ? "Ctrl+Shift+Enter" : "Ctrl+Enter");

    private void NotifyQueueShortcut()
    {
        if (!HasQueuedPrompts) return;
        var shift = QueueUsesShift;
        if (_lastQueueShift == shift) return;
        _lastQueueShift = shift;
        OnPropertyChanged(nameof(QueueUsesShift));
        OnPropertyChanged(nameof(QueuePrimaryKey));
        OnPropertyChanged(nameof(QueueHeadSendTip));
    }
}
