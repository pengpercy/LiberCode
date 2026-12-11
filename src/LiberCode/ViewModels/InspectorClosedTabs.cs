using System.Data.Common;
using CommunityToolkit.Mvvm.Input;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string ClosedInspectorTabSetting = "desktop.closed-inspector-tab";
    private bool _closedInspectorTabLoaded;
    private (string ThreadId, string Panel)? _closedInspectorTab;

    // Addresses, file contents, terminal state and private browser metadata
    // do not belong in history. Remember just the kind of an ordinary panel.
    private static bool IsReopenableInspectorTab(string panel) => panel is "Files" or "Diff";

    public bool CanReopenClosedInspectorTab
    {
        get
        {
            EnsureClosedInspectorTabLoaded();
            return _closedInspectorTab is { } entry && entry.ThreadId == ActiveThread?.ThreadId &&
                !_panelOrder.Contains(entry.Panel);
        }
    }

    private void EnsureClosedInspectorTabLoaded()
    {
        if (_closedInspectorTabLoaded) return;
        _closedInspectorTabLoaded = true;
        try
        {
            var value = PersistentEngine?.ReadSetting(ClosedInspectorTabSetting);
            if (value is null || value.Length > 262) return;
            var fields = value.Split('\t');
            if (fields is [var threadId, var panel] && ValidClosedInspectorThreadId(threadId) && IsReopenableInspectorTab(panel))
                _closedInspectorTab = (threadId, panel);
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history unavailable ({0}).", error.GetType().Name);
        }
    }

    private static bool ValidClosedInspectorThreadId(string threadId) =>
        threadId.Length is > 0 and <= 256 && !threadId.Any(char.IsControl);

    private void SetClosedInspectorTab((string ThreadId, string Panel)? entry)
    {
        _closedInspectorTabLoaded = true;
        _closedInspectorTab = entry;
        try
        {
            PersistentEngine?.WriteSetting(ClosedInspectorTabSetting, entry is { } value ? $"{value.ThreadId}\t{value.Panel}" : "");
        }
        catch (DbException error)
        {
            System.Diagnostics.Trace.TraceInformation("Closed inspector history could not be saved ({0}).", error.GetType().Name);
        }
        OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
    }

    [RelayCommand]
    internal async Task ReopenClosedInspectorTabAsync()
    {
        if (!CanReopenClosedInspectorTab || _closedInspectorTab is not { } entry) return;
        await SelectInspectorTabFromUserAsync(entry.Panel);
        if (ActiveThread?.ThreadId == entry.ThreadId && ActiveRightPanelTab == entry.Panel && IsRightPanelOpen &&
            _closedInspectorTab == entry)
            SetClosedInspectorTab(null);
    }
}
