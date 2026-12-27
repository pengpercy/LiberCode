namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool _findWorkRevealed;
    private bool _findUserMessageRevealed;

    public bool IsUserMessageDisclosureOpen
    {
        get => IsUserMessageExpanded || _findUserMessageRevealed;
        set
        {
            IsUserMessageExpanded = value;
            SetFindUserMessageRevealed(false);
        }
    }

    internal void SetFindUserMessageRevealed(bool value)
    {
        if (_findUserMessageRevealed == value) return;
        _findUserMessageRevealed = value;
        OnPropertyChanged(nameof(IsUserMessageDisclosureOpen));
        if (HasThreadSender)
        {
            OnPropertyChanged(nameof(ShowUserMessageContent));
            OnPropertyChanged(nameof(ShowUserTextBody));
        }
    }

    public bool IsWorkDisclosureOpen => IsWorkExpanded || _findWorkRevealed;

    internal void SetFindWorkRevealed(bool value)
    {
        if (_findWorkRevealed == value) return;
        _findWorkRevealed = value;
        if (value && IsPreparingWorkRows) FinishInteractiveWorkExpansion(_workPreparationRevision);
        OnPropertyChanged(nameof(IsWorkDisclosureOpen));
        if (_watchReply is not null) OnPropertyChanged(nameof(CollapsedWatchReply));
        OnPropertyChanged(nameof(ShowWorkDetails));
        OnPropertyChanged(nameof(ShowWorkImages));
        OnPropertyChanged(nameof(ShowWorkRowsDisclosure));
        OnPropertyChanged(nameof(PresentedWorkRows));
        NotifyCollapsedLatestCompaction();
    }
}
