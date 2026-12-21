using System.Collections.ObjectModel;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool _liveWorkCollapsed;
    private readonly ObservableCollection<object> _unfoldedLiveRows = [];

    public bool IsLiveWorkDisclosureOpen => !_liveWorkCollapsed;
    public bool ShowWorkImages => ShowWorkDetails && (!IsLive || IsLiveWorkDisclosureOpen) && !IsInterruptedWorkFoldClosed;

    internal void ToggleLiveWorkDisclosure()
    {
        if (!IsLive) return;
        _liveWorkCollapsed = !_liveWorkCollapsed;
        RefreshUnfoldedLiveRows();
        OnPropertyChanged(nameof(IsLiveWorkDisclosureOpen));
        OnPropertyChanged(nameof(ShowWorkImages));
        OnPropertyChanged(nameof(ShowLiveStatusRow));
        OnPropertyChanged(nameof(PresentedWorkRows));
        if (!_liveWorkCollapsed) _unfoldedLiveRows.Clear();
    }

    private void RefreshUnfoldedLiveRows()
    {
        if (!IsLive || !_liveWorkCollapsed) return;
        // Keep prose, steers, plan decisions and compaction boundaries in their
        // original order. Only hide activity detail and its nested work groups.
        TimelineWorkCollections.Reconcile(_unfoldedLiveRows, _workRows.Where(row => row switch
        {
            TurnActivityGroupViewModel => false,
            TurnActivityViewModel activity =>
                activity.IsProviderPlan || (_compactionIds?.ContainsKey(activity.Item.Id) ?? false),
            _ => true
        }).ToArray());
    }
}
