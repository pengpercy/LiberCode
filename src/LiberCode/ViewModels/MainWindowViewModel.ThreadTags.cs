using System.Data.Common;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string SidebarTagSettingKey = "workspace.sidebar.thread-tag";
    private string? _sidebarTagFilter;
    private IReadOnlySet<string>? _sidebarTaggedThreads;

    internal bool SupportsLocalThreadTags => PersistentEngine is not null;
    public bool CanFilterSidebarTags => SupportsLocalThreadTags;
    public string? SidebarTagFilter => _sidebarTagFilter;
    public bool HasSidebarTagFilter => _sidebarTagFilter is not null;
    public bool ShowEmptySidebarTagFilter => HasSidebarTagFilter &&
        RecentThreads.Count == 0 && RunningThreads.Count == 0 && SettledThreads.Count == 0;
    public string SidebarTagFilterLabel => _sidebarTagFilter is { } tag
        ? string.Format(UiText.T("会话标签筛选：{0}"), tag)
        : UiText.T("按会话标签筛选");

    internal IReadOnlyList<string> ReadThreadTags(string threadId) =>
        PersistentEngine?.ReadThreadTags(threadId) ?? [];

    internal ThreadTagChange SetThreadTag(string threadId, string? tag, bool tagged)
    {
        var result = PersistentEngine?.SetThreadTag(threadId, tag, tagged) ?? ThreadTagChange.ThreadUnavailable;
        if (result == ThreadTagChange.Applied)
        {
            // The tag dialog persists off the UI thread. Only the dispatcher
            // may rebuild the observable sidebar and search collections.
            if (Dispatcher.UIThread.CheckAccess()) Refresh();
            else Dispatcher.UIThread.Post(Refresh);
        }
        return result;

        void Refresh()
        {
            if (!_hostLifetime.IsCancellationRequested && HasSidebarTagFilter)
                UpdateThreadRows();
        }
    }

    internal bool IsInSidebarProjectAndArchiveScope(ThreadRecord thread) =>
        !_archivedThreads.Contains(thread.ThreadId) &&
        Projects.FirstOrDefault(project => project.Id == thread.ProjectId)?.IsArchived != true &&
        IsProjectInSidebarScope(thread.ProjectId);

    internal bool IsInSidebarTagScope(string threadId) =>
        !HasSidebarTagFilter || _sidebarTaggedThreads?.Contains(threadId) == true;

    internal IReadOnlyList<string> ReadSidebarTagChoices()
    {
        try
        {
            return PersistentEngine?.ReadThreadTagsInScope(Threads.Where(IsInSidebarProjectAndArchiveScope)
                .Select(thread => thread.ThreadId).ToHashSet(StringComparer.Ordinal)) ?? [];
        }
        catch (DbException exception)
        {
            System.Diagnostics.Trace.TraceWarning("Could not read sidebar tag choices: {0}", exception.ErrorCode);
            return [];
        }
    }

    internal void SetSidebarTagFilter(string? input)
    {
        if (PersistentEngine is not { } store) return;
        var next = SqliteOrchestrationEngine.NormalizeThreadTag(input);
        if ((input is not null && next is null) || _sidebarTagFilter == next) return;
        try { store.WriteSetting(SidebarTagSettingKey, next ?? ""); }
        catch (DbException exception)
        {
            System.Diagnostics.Trace.TraceWarning("Could not save sidebar tag scope: {0}", exception.ErrorCode);
        }

        _sidebarTagFilter = next;
        _runningLimit = _settledLimit = ShelfInitialCount;
        UpdateThreadRows();
        OnPropertyChanged(nameof(SidebarTagFilter));
        OnPropertyChanged(nameof(HasSidebarTagFilter));
        OnPropertyChanged(nameof(SidebarTagFilterLabel));
    }

    private void RefreshSidebarTagMembership()
    {
        if (_sidebarTagFilter is not { } tag)
        {
            _sidebarTaggedThreads = null;
            return;
        }
        try { _sidebarTaggedThreads = PersistentEngine?.ReadThreadIdsWithTag(tag); }
        catch (DbException exception)
        {
            // A read error must not widen the filter or re-enable hidden batch
            // actions. Fail closed and let the user explicitly clear the filter.
            _sidebarTaggedThreads = null;
            System.Diagnostics.Trace.TraceWarning("Could not read sidebar tag scope: {0}", exception.ErrorCode);
        }
    }
}
