using System.Data.Common;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record SidebarActiveGroupSection(string? Name, IReadOnlyList<ThreadRow> Rows,
    SidebarActiveGroupFoldKey? FoldKey = null, bool IsCollapsed = false)
{
    public bool IsFirstUnpinnedSection { get; init; }
}
internal sealed record SidebarActiveGroupMenu(ThreadRow Row, long Visit, SidebarActiveGroupState State, Guid? CurrentGroup);

public sealed partial class MainWindowViewModel
{
    private bool _sidebarActiveGroupsLoaded;
    private SidebarActiveGroupState? _sidebarActiveGroups;
    private SidebarActiveGroupFoldState? _sidebarActiveGroupFold;
    private bool _sidebarActiveGroupFoldLoaded;
    private string? _sidebarGroupVisitThread;
    private SidebarActiveGroupFoldKey? _temporarilyRevealedSidebarGroup;
    private IReadOnlyList<SidebarActiveGroupSection> _sidebarActiveGroupSections = [];
    public IReadOnlyList<SidebarActiveGroupSection> SidebarActiveGroupSections => _sidebarActiveGroupSections;
    public bool HasSidebarActiveGroupSections => _sidebarActiveGroupSections.Count != 0;

    internal SidebarActiveGroupMenu? CaptureSidebarActiveGroupMenu(ThreadRow row)
    {
        if (!CanGroupSidebarActiveRow(row) || PersistentEngine is not { } store) return null;
        try
        {
            if (!SidebarActiveGroupDocument.TryRead(store.ReadSetting(SidebarActiveGroupDocument.Key), out var state)) return null;
            if (_sidebarActiveGroups?.Revision != state.Revision)
            {
                _sidebarActiveGroupsLoaded = true;
                _sidebarActiveGroups = state;
                RefreshSidebarActiveGroupProjection();
            }
            var project = state.Projects.FirstOrDefault(item => item.ProjectId == row.Thread.ProjectId);
            var member = project?.Members.FirstOrDefault(item => item.ThreadId == row.Thread.ThreadId);
            return new(row, ComposerDraftVisit, state, member?.GroupId);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return null; }
    }

    internal SidebarActiveGroupMenu? CaptureSidebarActiveGroupRename(SidebarActiveGroupSection section)
    {
        if (section.FoldKey is not { } key || section.Name is null ||
            !SidebarActiveGroupSections.Any(current => ReferenceEquals(current, section)) ||
            section.Rows.FirstOrDefault(CanGroupSidebarActiveRow) is not { } witness ||
            CaptureSidebarActiveGroupMenu(witness) is not { State.Enabled: true } menu ||
            !SidebarActiveGroupSections.Any(current => ReferenceEquals(current, section)) ||
            menu.CurrentGroup != key.GroupId || witness.Thread.ProjectId != key.ProjectId ||
            !menu.State.Projects.Any(project => project.ProjectId == key.ProjectId &&
                project.Groups.Any(group => group.Id == key.GroupId && group.Name == section.Name))) return null;
        return menu;
    }

    internal bool RenameSidebarActiveGroup(SidebarActiveGroupSection section, SidebarActiveGroupMenu menu, string name)
    {
        if (section.FoldKey is not { } key || section.Name is null ||
            !SidebarActiveGroupSections.Any(current => ReferenceEquals(current, section)) ||
            menu.CurrentGroup != key.GroupId || menu.Row.Thread.ProjectId != key.ProjectId) return false;
        if (name == section.Name)
            return menu.Visit == ComposerDraftVisit && CanGroupSidebarActiveRow(menu.Row);
        return ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.Rename(raw, menu.State.Revision,
            key.ProjectId, key.GroupId, name));
    }

    internal bool DissolveSidebarActiveGroup(SidebarActiveGroupSection section, SidebarActiveGroupMenu menu)
    {
        if (section.FoldKey is not { } key ||
            !SidebarActiveGroupSections.Any(current => ReferenceEquals(current, section)) ||
            menu.CurrentGroup != key.GroupId || menu.Row.Thread.ProjectId != key.ProjectId) return false;
        return ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.Dissolve(raw, menu.State.Revision,
            key.ProjectId, key.GroupId));
    }

    internal bool SetSidebarActiveGroupsEnabled(SidebarActiveGroupMenu menu, bool enabled) =>
        ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.SetEnabled(raw, menu.State.Revision, enabled));

    internal bool AssignSidebarActiveGroup(SidebarActiveGroupMenu menu, string? requestedName, Guid? exactDestination = null) =>
        ApplySidebarActiveGroups(menu, raw => SidebarActiveGroupDocument.Move(raw, menu.State.Revision,
            menu.Row.Thread.ProjectId, menu.Row.Thread.ThreadId, menu.CurrentGroup, requestedName, exactDestination));

    private bool ApplySidebarActiveGroups(SidebarActiveGroupMenu menu, Func<string?, string?> transform)
    {
        if (PersistentEngine is not { } store || menu.Visit != ComposerDraftVisit ||
            !CanGroupSidebarActiveRow(menu.Row)) return false;
        try
        {
            if (!store.TryTransformSetting(SidebarActiveGroupDocument.Key, raw =>
                menu.Visit == ComposerDraftVisit && CanGroupSidebarActiveRow(menu.Row) ? transform(raw) : null,
                timeoutSeconds: 1)) return false;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
        _sidebarActiveGroupsLoaded = false;
        RefreshSidebarActiveGroupProjection();
        return true;
    }

    private bool CanGroupSidebarActiveRow(ThreadRow row)
    {
        return !IsStaticPreview && !IsOrchestrationClosing && !IsScheduledWorker && PersistentEngine is not null &&
            !IsSearchingThreads && HasLocalActiveGroupOwner(row) &&
            VisibleRecentThreads.Any(current => ReferenceEquals(current, row));
    }

    private bool HasLocalActiveGroupOwner(ThreadRow row)
    {
        var thread = row.Thread;
        return !row.Project.IsRemote && !row.Project.IsArchived && row.Project.Location.Length > 0 &&
            row.Project.Id == thread.ProjectId && Projects.Any(project => ReferenceEquals(project, row.Project)) &&
            !row.IsRunning && !row.CheckoutMissing && row.SnoozedUntil is null &&
            !thread.IsPinned && !thread.IsSettled && !_archivedThreads.Contains(thread.ThreadId) &&
            thread.ImportedConversation is null && thread.LocalSideChatParentId is null &&
            _delegations.FindByChild(thread.ThreadId) is null;
    }

    internal IEnumerable<ThreadRow> SidebarPresentedRecentThreads() =>
        HasSidebarActiveGroupSections
            ? SidebarActiveGroupSections.SelectMany(section => section.IsCollapsed
                ? section.Rows.Where(row => row.IsSelected) : section.Rows)
            : VisibleRecentThreads;

    internal bool ToggleSidebarActiveGroupFold(SidebarActiveGroupSection source)
    {
        if (source.FoldKey is not { } key || PersistentEngine is not { } store || IsSearchingThreads ||
            !SidebarActiveGroupSections.Any(section => ReferenceEquals(section, source)) ||
            _sidebarActiveGroupFold is not { } expected) return false;
        try
        {
            var desired = !source.IsCollapsed;
            if (!SidebarActiveGroupFold.TryRead(store.ReadSetting(SidebarActiveGroupFold.Key), out var current)) return false;
            if (desired != current.Collapsed.Contains(key))
            {
                if (current.Revision != expected.Revision || !store.TryTransformSetting(SidebarActiveGroupFold.Key,
                    raw => SidebarActiveGroupFold.Change(raw, expected.Revision, key, desired), timeoutSeconds: 1))
                    return false;
            }
            if (_temporarilyRevealedSidebarGroup == key) _temporarilyRevealedSidebarGroup = null;
            _sidebarActiveGroupFoldLoaded = false;
            RefreshSidebarActiveGroupProjection();
            return true;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { return false; }
    }

    private void LoadSidebarActiveGroupFold()
    {
        if (_sidebarActiveGroupFoldLoaded) return;
        _sidebarActiveGroupFoldLoaded = true;
        _sidebarActiveGroupFold = null;
        try
        {
            if (PersistentEngine is { } store && SidebarActiveGroupFold.TryRead(store.ReadSetting(SidebarActiveGroupFold.Key), out var saved))
                _sidebarActiveGroupFold = saved;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
    }

    private void RefreshSidebarActiveGroupProjection()
    {
        if (!_sidebarActiveGroupsLoaded)
        {
            _sidebarActiveGroupsLoaded = true;
            _sidebarActiveGroups = null;
            try
            {
                if (!IsStaticPreview && PersistentEngine is { } store &&
                    SidebarActiveGroupDocument.TryRead(store.ReadSetting(SidebarActiveGroupDocument.Key), out var saved))
                    _sidebarActiveGroups = saved;
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
        }

        if (_sidebarActiveGroups is not { Enabled: true, Projects.Length: > 0 } state)
        {
            _temporarilyRevealedSidebarGroup = null;
            _sidebarGroupVisitThread = null;
            SetSidebarActiveGroupProjection([]);
            return;
        }
        LoadSidebarActiveGroupFold();
        var memberships = new Dictionary<(string ProjectId, string ThreadId), SidebarActiveGroup>();
        foreach (var project in state.Projects)
        {
            var groups = project.Groups.ToDictionary(group => group.Id);
            foreach (var member in project.Members)
                memberships[(project.ProjectId, member.ThreadId)] = groups[member.GroupId];
        }

        var activeThreadId = ActiveThread?.ThreadId;
        if (!string.Equals(activeThreadId, _sidebarGroupVisitThread, StringComparison.Ordinal))
        {
            // Search or another explicit navigation can select a hidden
            // member. Only a new visit reveals it; this never writes a fold.
            _sidebarGroupVisitThread = activeThreadId;
            _temporarilyRevealedSidebarGroup = ActiveThread is { } active &&
                memberships.TryGetValue((active.ProjectId, active.ThreadId), out var activeGroup)
                    ? new(active.ProjectId, activeGroup.Id) : null;
        }

        var named = new Dictionary<(string ProjectId, Guid GroupId), (string Name, List<ThreadRow> Rows)>();
        var groupByRow = new Dictionary<ThreadRow, (string ProjectId, Guid GroupId)>(ReferenceEqualityComparer.Instance);
        foreach (var row in VisibleRecentThreads)
        {
            // The existing shelf and filters remain authoritative; only their
            // real rows can appear in a section. This is not a membership write.
            if (!HasLocalActiveGroupOwner(row) || !memberships.TryGetValue((row.Thread.ProjectId, row.Thread.ThreadId), out var group)) continue;
            var key = (row.Thread.ProjectId, group.Id);
            if (!named.TryGetValue(key, out var display))
                named[key] = display = (group.Name, []);
            display.Rows.Add(row);
            groupByRow.Add(row, key);
        }

        if (named.Count == 0)
        {
            SetSidebarActiveGroupProjection([]);
            return;
        }

        var sections = new List<SidebarActiveGroupSection>();
        var shown = new HashSet<(string ProjectId, Guid GroupId)>();
        foreach (var row in VisibleRecentThreads)
        {
            if (!groupByRow.TryGetValue(row, out var key))
                sections.Add(new(null, [row]));
            else if (shown.Add(key))
            {
                var group = named[key];
                var foldKey = new SidebarActiveGroupFoldKey(key.ProjectId, key.GroupId);
                var collapsed = _sidebarActiveGroupFold?.Collapsed.Contains(foldKey) == true &&
                    _temporarilyRevealedSidebarGroup != foldKey;
                sections.Add(new(group.Name, group.Rows, foldKey, collapsed));
            }
        }
        // A physical top marker belongs to the first ordinary Active
        // section, never a pinned row or a project draft above this list.
        var first = sections.FindIndex(section => section.Rows.Count > 0 && !section.Rows[0].Thread.IsPinned);
        if (first >= 0) sections[first] = sections[first] with { IsFirstUnpinnedSection = true };
        SetSidebarActiveGroupProjection(sections);
    }

    private void SetSidebarActiveGroupProjection(IReadOnlyList<SidebarActiveGroupSection> sections)
    {
        if (_sidebarActiveGroupSections.Count == sections.Count &&
            _sidebarActiveGroupSections.Zip(sections).All(pair => pair.First.Name == pair.Second.Name &&
                pair.First.FoldKey == pair.Second.FoldKey && pair.First.IsCollapsed == pair.Second.IsCollapsed &&
                pair.First.IsFirstUnpinnedSection == pair.Second.IsFirstUnpinnedSection &&
                pair.First.Rows.SequenceEqual(pair.Second.Rows, ReferenceEqualityComparer.Instance)))
        {
            RefreshSidebarGroupRankAvailability();
            return;
        }
        _sidebarActiveGroupSections = sections;
        OnPropertyChanged(nameof(SidebarActiveGroupSections));
        OnPropertyChanged(nameof(HasSidebarActiveGroupSections));
        RefreshSidebarGroupRankAvailability();
    }
}
