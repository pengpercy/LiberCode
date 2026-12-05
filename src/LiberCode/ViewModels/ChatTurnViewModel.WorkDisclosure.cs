namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private const int DeferredWorkRowsThreshold = 12;
    private int _workPreparationRevision;
    public bool IsPreparingWorkRows { get; private set; }

    internal int? BeginInteractiveWorkToggle(bool canDefer)
    {
        int? revision = null;
        if (canDefer && ShowWorkHeader && !IsWorkDisclosureOpen && !_hasPresentedWork &&
            _workRows.Count >= DeferredWorkRowsThreshold)
        {
            revision = ++_workPreparationRevision;
            IsPreparingWorkRows = true;
            OnPropertyChanged(nameof(IsPreparingWorkRows));
        }
        ToggleWork();
        return revision;
    }

    internal void FinishInteractiveWorkExpansion(int revision)
    {
        if (revision != _workPreparationRevision || !IsPreparingWorkRows || !IsWorkExpanded) return;
        _hasPresentedWork = true;
        CancelWorkPreparation();
    }

    internal void EnsureWorkExpandedForNavigation()
    {
        IsWorkExpanded = true;
        if (IsPreparingWorkRows) FinishInteractiveWorkExpansion(_workPreparationRevision);
    }

    private void CancelWorkPreparation()
    {
        if (!IsPreparingWorkRows) return;
        _workPreparationRevision++;
        IsPreparingWorkRows = false;
        OnPropertyChanged(nameof(IsPreparingWorkRows));
        OnPropertyChanged(nameof(PresentedWorkRows));
    }
}
