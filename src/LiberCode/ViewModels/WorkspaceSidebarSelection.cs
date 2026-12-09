namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Marks rows for display only. The caller supplies the visible range; a
    // stale row no longer in sidebar scope must not be marked.
    internal void MarkSidebarThreads(IEnumerable<string> threadIds)
    {
        var ids = threadIds.ToHashSet(StringComparer.Ordinal);
        var changed = false;
        foreach (var thread in Threads)
        {
            if (ids.Contains(thread.ThreadId) && IsInSidebarSearchScope(thread))
                changed |= _batchSelection.Add(thread.ThreadId);
        }
        if (changed) UpdateThreadRows();
    }
}
