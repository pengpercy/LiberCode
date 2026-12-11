using System.Data.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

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

    [RelayCommand]
    private void LinkActiveThreadToLocalIssue() => ChangeLocalIssueLink(linked: true);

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
