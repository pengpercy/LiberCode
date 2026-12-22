using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record LocalIssuePickerCandidate(string ThreadId, string Title);

public sealed partial class MainWindowViewModel
{
    [ObservableProperty] private string _localIssueTracker = "";
    [ObservableProperty] private string _localIssueHost = "";
    [ObservableProperty] private string _localIssueScope = "";
    [ObservableProperty] private string _localIssueKey = "";
    [ObservableProperty] private IReadOnlyList<LocalIssueLinkedThread> _localIssueThreads = [];
    [ObservableProperty] private string _localIssueFeedback = "";

    [RelayCommand]
    private void FindLocalIssueThreads()
    {
        LocalIssueThreads = [];
        if (PersistentEngine is not { } store) return;
        try
        {
            LocalIssueThreads = store.FindLocalIssueThreads(LocalIssueTracker, LocalIssueHost, LocalIssueScope, LocalIssueKey);
            LocalIssueFeedback = LocalIssueThreads.Count == 0 ? UiText.T("没有找到此 Issue 的本机关联会话。") : "";
        }
        catch (DbException) { LocalIssueFeedback = UiText.T("暂时无法读取本机关联。"); }
    }

    private sealed record LocalIssuePickerOwner(ProjectOption Project, long Visit,
        string Tracker, string Host, string Scope, string Key, string HiddenTagSetting);
    private LocalIssuePickerOwner? _localIssuePickerOwner;
    [ObservableProperty] private bool _isLocalIssueThreadPickerOpen;
    [ObservableProperty] private string _localIssueThreadPickerQuery = "";
    [ObservableProperty] private IReadOnlyList<LocalIssuePickerCandidate> _localIssuePickerCandidates = [];
    public string LocalIssueAssociationLabel => UiText.T(ActiveThread is null ? "关联会话" : "关联当前会话");

    partial void OnLocalIssueTrackerChanged(string value) => CancelLocalIssueThreadPicker();
    partial void OnLocalIssueHostChanged(string value) => CancelLocalIssueThreadPicker();
    partial void OnLocalIssueScopeChanged(string value) => CancelLocalIssueThreadPicker();
    partial void OnLocalIssueKeyChanged(string value) => CancelLocalIssueThreadPicker();
    partial void OnLocalIssueThreadPickerQueryChanged(string value) => RefreshLocalIssuePickerCandidates();

    private bool OwnsLocalIssuePicker(LocalIssuePickerOwner owner) =>
        !IsOrchestrationClosing && !IsStaticPreview && !IsImportedPreview && PersistentEngine is not null &&
        IsRightPanelOpen && IsLinkedItemsTab && ActiveThread is null && IsNamedProjectDraft &&
        ReferenceEquals(DraftProject, owner.Project) && ReferenceEquals(CurrentProject, owner.Project) &&
        Projects.Contains(owner.Project) && !owner.Project.IsRemote && !owner.Project.IsArchived &&
        ComposerDraftVisit == owner.Visit && LocalIssueTracker == owner.Tracker && LocalIssueHost == owner.Host &&
        LocalIssueScope == owner.Scope && LocalIssueKey == owner.Key &&
        string.Join('\n', _sidebarHiddenTags) == owner.HiddenTagSetting;

    private bool IsLocalIssuePickerCandidate(ThreadRecord thread, LocalIssuePickerOwner owner) =>
        thread.ProjectId == owner.Project.Id && thread.LocalSideChatParentId is null &&
        thread.ImportedConversation is null && IsAvailableLocalThread(thread);

    private void OpenLocalIssueThreadPicker()
    {
        CancelLocalIssueThreadPicker();
        if (DraftProject is not { } project ||
            !SqliteOrchestrationEngine.IsValidLocalIssueIdentity(LocalIssueTracker, LocalIssueHost,
                LocalIssueScope, LocalIssueKey)) return;
        var owner = new LocalIssuePickerOwner(project, ComposerDraftVisit,
            LocalIssueTracker, LocalIssueHost, LocalIssueScope, LocalIssueKey, string.Join('\n', _sidebarHiddenTags));
        if (!OwnsLocalIssuePicker(owner)) return;
        _localIssuePickerOwner = owner;
        RefreshLocalIssuePickerCandidates();
        IsLocalIssueThreadPickerOpen = ReferenceEquals(_localIssuePickerOwner, owner);
    }

    private void RefreshLocalIssuePickerCandidates()
    {
        if (_localIssuePickerOwner is not { } owner) return;
        if (!OwnsLocalIssuePicker(owner)) { CancelLocalIssueThreadPicker(); return; }
        var query = LocalIssueThreadPickerQuery.Trim();
        try
        {
            // Read only the existing local links for this exact user-entered identity.
            var store = PersistentEngine!;
            if ((store.ReadSetting(SidebarHiddenTagsSettingKey) ?? "") != owner.HiddenTagSetting)
            {
                CancelLocalIssueThreadPicker();
                return;
            }
            var hidden = store.ReadThreadIdsWithAnyTag(_sidebarHiddenTags);
            var linked = store.FindLocalIssueThreads(owner.Tracker, owner.Host, owner.Scope, owner.Key)
                .Select(row => row.ThreadId).ToHashSet(StringComparer.Ordinal);
            LocalIssuePickerCandidates = Threads.Where(thread => IsLocalIssuePickerCandidate(thread, owner) &&
                    !hidden.Contains(thread.ThreadId) && !linked.Contains(thread.ThreadId) &&
                    thread.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(thread => thread.LastActivityAt)
                .ThenBy(thread => thread.ThreadId, StringComparer.Ordinal)
                .Take(100).Select(thread => new LocalIssuePickerCandidate(thread.ThreadId, thread.Title)).ToArray();
        }
        catch (DbException)
        {
            CancelLocalIssueThreadPicker();
            LocalIssueFeedback = UiText.T("暂时无法读取本机关联。");
        }
    }

    [RelayCommand]
    private void CancelLocalIssueThreadPicker()
    {
        _localIssuePickerOwner = null;
        IsLocalIssueThreadPickerOpen = false;
        LocalIssuePickerCandidates = [];
        LocalIssueThreadPickerQuery = "";
    }

    [RelayCommand]
    private void SelectLocalIssuePickerThread(LocalIssuePickerCandidate? candidate)
    {
        if (candidate is null || _localIssuePickerOwner is not { } owner || !OwnsLocalIssuePicker(owner) ||
            !IsLocalIssueThreadPickerOpen || !LocalIssuePickerCandidates.Any(row => ReferenceEquals(row, candidate)) ||
            Threads.FirstOrDefault(thread => thread.ThreadId == candidate.ThreadId) is not { } thread ||
            thread.Title != candidate.Title || !IsLocalIssuePickerCandidate(thread, owner) ||
            PersistentEngine is not { } store) return;
        try
        {
            // One explicit selection; the durable link operation independently
            // checks project ownership, archived state and ordinary local identity.
            if (store.TryLinkUnarchivedLocalIssueThread(owner.Project.Id, owner.Project.Location, thread.ThreadId,
                    candidate.Title, owner.HiddenTagSetting, owner.Tracker, owner.Host, owner.Scope, owner.Key))
            {
                CancelLocalIssueThreadPicker();
                FindLocalIssueThreads();
                LocalIssueFeedback = UiText.T("已保存本机关联。");
            }
            else CancelLocalIssueThreadPicker();
        }
        catch (DbException) { LocalIssueFeedback = UiText.T("暂时无法保存本机关联。"); }
    }

    [RelayCommand]
    private void LinkActiveThreadToLocalIssue()
    {
        if (ActiveThread is null) OpenLocalIssueThreadPicker();
        else ChangeLocalIssueLink(linked: true);
    }

    [RelayCommand]
    private void UnlinkActiveThreadFromLocalIssue() => ChangeLocalIssueLink(linked: false);

    private void ChangeLocalIssueLink(bool linked)
    {
        if (PersistentEngine is not { } store || ActiveThread is not { } thread ||
            CurrentProject is not { IsRemote: false, IsArchived: false }) return;
        try
        {
            var changed = store.SetLocalIssueThreadLink(thread.ThreadId, LocalIssueTracker, LocalIssueHost,
                LocalIssueScope, LocalIssueKey, linked);
            FindLocalIssueThreads();
            if (changed)
                LocalIssueFeedback = UiText.T(linked ? "已保存本机关联。" : "已移除本机关联。");
        }
        catch (DbException) { LocalIssueFeedback = UiText.T("暂时无法保存本机关联。"); }
    }

    [RelayCommand]
    private Task OpenLocalIssueThreadAsync(LocalIssueLinkedThread? row)
    {
        var thread = row is not null && LocalIssueThreads.Contains(row)
            ? Threads.FirstOrDefault(item => item.ThreadId == row.ThreadId) : null;
        return thread is null ? Task.CompletedTask : SelectThreadAfterDraftAsync(thread, fromSidebar: false);
    }
}
