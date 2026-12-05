using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool UserDeliveryPreparing => IsLive && !IsAgentWake &&
        Record.Execution is { Started: false, LocalSettlementStartedAt: null, Status:
            not (ThreadStatus.Failed or ThreadStatus.Interrupted or ThreadStatus.Cancelled) };

    public bool HasPendingUserAttachments =>
        UserDeliveryPreparing && ExpectsAttachments && !HasMessageAttachments;

    public bool UserDeliveryIsFailure => !IsAgentWake && Record.Execution is { Started: false, Status: ThreadStatus.Failed };

    private bool UserDeliveryWasCancelled => !IsAgentWake &&
        Record.Execution is { Started: false, Status: ThreadStatus.Interrupted or ThreadStatus.Cancelled };

    // Attachments alone are a valid optimistic submission. The same turn/bubble
    // survives preparation and is filled in by SetMessageAttachments later.
    public bool ShowUserDeliveryBubble => HasUserBubble || HasPendingUserAttachments ||
        ExpectsAttachments && (UserDeliveryIsFailure || UserDeliveryWasCancelled);

    public string UserDeliveryStatus => !ShowUserDeliveryBubble ? ""
        : UserDeliveryIsFailure ? UiText.T("消息未发送")
        : UserDeliveryWasCancelled ? UiText.T("已取消发送")
        : UserDeliveryPreparing && !HasPendingUserAttachments ? UiText.T("正在准备发送…")
        : "";

    public bool HasUserDeliveryStatus => UserDeliveryStatus.Length > 0;

    internal void RefreshUserDelivery()
    {
        OnPropertyChanged(nameof(ShowUserDeliveryBubble));
        OnPropertyChanged(nameof(HasPendingUserAttachments));
        OnPropertyChanged(nameof(UserDeliveryIsFailure));
        OnPropertyChanged(nameof(UserDeliveryStatus));
        OnPropertyChanged(nameof(HasUserDeliveryStatus));
    }
}
