using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private ClosedInspectorHistory? _closedInspectorHistory;
    private string? LocalPanelOwner => CurrentProject is { IsRemote: false, IsArchived: false }
        ? ActiveThread?.ThreadId : null;

    public bool CanReopenClosedInspectorTab => LocalPanelOwner is { } owner &&
        ClosedPanels().Next(owner, _panelOrder) is not null;

    private ClosedInspectorHistory ClosedPanels(bool refresh = false)
    {
        if (!refresh && _closedInspectorHistory is { } current) return current;
        try
        {
            if (PersistentEngine is { } store)
                return _closedInspectorHistory = store.ReadClosedInspectorHistory();
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history unavailable ({0}).", error.GetType().Name);
        }
        return _closedInspectorHistory ??= ClosedInspectorHistory.Read(null);
    }

    private void UpdateClosedPanels(string owner, string panel, string[]? openBefore = null)
    {
        var history = ClosedPanels();
        try
        {
            _closedInspectorHistory = PersistentEngine?.UpdateClosedInspectorHistory(owner, panel, openBefore) ??
                (openBefore is null ? history.Close(owner, panel) : history.Consume(owner, _panelOrder));
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history could not be saved ({0}).", error.GetType().Name);
            _closedInspectorHistory = openBefore is null ? history.Close(owner, panel) : history.Consume(owner, _panelOrder);
        }
        OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
    }

    [RelayCommand]
    internal async Task ReopenClosedInspectorTabAsync()
    {
        if (LocalPanelOwner is not { } owner) return;
        var history = ClosedPanels(refresh: true);
        if (history.Next(owner, _panelOrder) is not { } panel)
        {
            OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
            return;
        }
        var openBefore = _panelOrder.ToArray();
        // The normal tab switch flushes an edited file and validates editor ownership.
        // Keep the offer if the save fails, selection changes, or a later close replaces it.
        await SelectInspectorTabFromUserAsync(panel);
        if (LocalPanelOwner == owner && ActiveRightPanelTab == panel && IsRightPanelOpen &&
            ReferenceEquals(history, _closedInspectorHistory))
            UpdateClosedPanels(owner, panel, openBefore);
    }
}
