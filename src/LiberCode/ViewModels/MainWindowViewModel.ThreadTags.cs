using System.Data.Common;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string SidebarTagSettingKey = "workspace.sidebar.thread-tag";
    private string? _sidebarTagFilter;
    internal const string SidebarHiddenTagsSettingKey = "workspace.sidebar.hidden-thread-tags";
    private string[] _sidebarHiddenTags = [];
    private IReadOnlySet<string>? _sidebarHiddenThreads;
    internal IReadOnlyList<string> SidebarHiddenTags => _sidebarHiddenTags;
    public bool HasSidebarTagScope => HasSidebarTagFilter || _sidebarHiddenTags.Length > 0;
    private IReadOnlySet<string>? _sidebarTaggedThreads;

    internal bool SupportsLocalThreadTags => PersistentEngine is not null;
    public bool CanFilterSidebarTags => SupportsLocalThreadTags;
    public string? SidebarTagFilter => _sidebarTagFilter;
    public bool HasSidebarTagFilter => _sidebarTagFilter is not null;
    public bool ShowEmptySidebarTagFilter => HasSidebarTagScope &&
        RecentThreads.Count == 0 && RunningThreads.Count == 0 && SettledThreads.Count == 0;
    public string SidebarTagFilterLabel => _sidebarTagFilter is { } tag
        ? string.Format(UiText.T("会话标签筛选：{0}"), tag)
        : _sidebarHiddenTags.Length > 0 ? UiText.T("已隐藏部分会话标签") : UiText.T("按会话标签筛选");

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
            if (_hostLifetime.IsCancellationRequested || !HasSidebarTagScope) return;
            UpdateThreadRows();
            if (_sidebarHiddenTags.Length > 0 && SelectedPullRequest is { } selected)
                RefreshPrLinkedThreadSummaries(selected);
        }
    }

    internal bool IsInSidebarProjectAndArchiveScope(ThreadRecord thread) =>
        !_archivedThreads.Contains(thread.ThreadId) &&
        Projects.FirstOrDefault(project => project.Id == thread.ProjectId)?.IsArchived != true &&
        IsProjectInSidebarScope(thread.ProjectId);

    internal bool IsInSidebarTagScope(string threadId) =>
        (!HasSidebarTagFilter || _sidebarTaggedThreads?.Contains(threadId) == true) &&
        !IsHiddenBySidebarTags(threadId);

    private bool IsHiddenBySidebarTags(string threadId) =>
        _sidebarHiddenTags.Length > 0 && _sidebarHiddenThreads?.Contains(threadId) != false;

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
        OnPropertyChanged(nameof(HasSidebarTagScope));
        OnPropertyChanged(nameof(SidebarTagFilterLabel));
    }

    private void RefreshSidebarTagMembership()
    {
        try
        {
            _sidebarTaggedThreads = _sidebarTagFilter is { } tag ? PersistentEngine?.ReadThreadIdsWithTag(tag) : null;
            _sidebarHiddenThreads = _sidebarHiddenTags.Length > 0 && PersistentEngine is { } store
                ? Core.Orchestration.LocalThreadTagVisibility.Hidden(
                    Threads.Select(thread => thread.ThreadId).ToHashSet(StringComparer.Ordinal),
                    _delegations.ReadTagVisibilityParents(), store.ReadThreadIdsWithAnyTag(_sidebarHiddenTags))
                : null;
        }
        catch (DbException exception)
        {
            // Failed reads must not show hidden rows or re-enable hidden batch actions.
            _sidebarTaggedThreads = null;
            _sidebarHiddenThreads = null;
            System.Diagnostics.Trace.TraceWarning("Could not read sidebar tag scope: {0}", exception.ErrorCode);
        }
    }

    internal void SetSidebarHiddenTag(string input, bool hidden)
    {
        if (SqliteOrchestrationEngine.NormalizeThreadTag(input) is not { } tag ||
            _sidebarHiddenTags.Contains(tag, StringComparer.Ordinal) == hidden) return;
        SetSidebarHiddenTags(hidden ? [.._sidebarHiddenTags, tag] : _sidebarHiddenTags.Where(item => item != tag).ToArray());
    }

    internal void ClearSidebarHiddenTags() => SetSidebarHiddenTags([]);

    private void SetSidebarHiddenTags(string[] tags)
    {
        if (PersistentEngine is not { } store) return;
        try { store.WriteSetting(SidebarHiddenTagsSettingKey, string.Join('\n', tags)); }
        catch (DbException exception)
        {
            System.Diagnostics.Trace.TraceWarning("Could not save hidden sidebar tags: {0}", exception.ErrorCode);
            return;
        }
        _sidebarHiddenTags = tags;
        _runningLimit = _settledLimit = ShelfInitialCount;
        UpdateThreadRows();
        OnPropertyChanged(nameof(HasSidebarTagScope));
        OnPropertyChanged(nameof(SidebarTagFilterLabel));
    }
}
