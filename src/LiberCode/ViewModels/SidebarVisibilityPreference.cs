using System.Data.Common;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string SidebarVisibilityKey = "desktop.sidebar-open";

    private bool ReadSidebarVisibilityPreference()
    {
        if (IsScheduledWorker) return true;
        try { return PersistentEngine?.ReadSetting(SidebarVisibilityKey) != "false"; }
        catch (DbException) { return true; }
    }

    private void WriteSidebarVisibilityPreference(bool open)
    {
        if (IsScheduledWorker || PersistentEngine is not { } store) return;
        // Persist only the desktop toggle, not a transient reveal for search,
        // a window's responsive geometry, or preview initialization.
        try { store.TryTransformSetting(SidebarVisibilityKey, _ => open ? "true" : "false", timeoutSeconds: 1); }
        catch (DbException) { /* The live window can still toggle while the store is locked. */ }
    }
}
