using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool OwnsInspectorPullRequest(PullRequestItemViewModel row, InspectorReviewDraftSource source) =>
        ReferenceEquals(SelectedPullRequest, row) && InspectorRecentPullRequests.Contains(row) &&
        source.Request == _workspaceRequest && IsRightPanelOpen && IsPullRequestTab && !IsOrchestrationClosing &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == source.ProjectId &&
        ActiveThread is { } thread && thread.ThreadId == source.ThreadId && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId) &&
        ProjectWorkspace.PathComparer.Equals(source.Directory, InspectorWorkingDirectory) &&
        PullRequestDraftContext.CanonicalOpenPullRequestUrl(row.Model, source.Repository) == source.Url;

    internal PullRequestCommentItem? LoadedIssueComment(Uri uri)
    {
        if (SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            !OwnsInspectorPullRequest(row, source) ||
            !uri.OriginalString.StartsWith(source.Url + "#issuecomment-", StringComparison.Ordinal)) return null;

        // The same text may appear in different replies. A repeated provider URL is ambiguous.
        return row.Comments.Where(comment => comment.IssueCommentUrl == uri.OriginalString)
            .Take(2).ToArray() is [var only] ? only : null;
    }

    private void RefreshSelectedPullRequestLink(PullRequestItemViewModel? row)
    {
        if (row is null) return;
        row.ThreadLinkAction = "";
        if (row.ReviewDraftSource is not { ThreadId: { } id } source ||
            !OwnsInspectorPullRequest(row, source) || PersistentEngine is not { } store) return;
        try
        {
            row.IsLocallyLinked = store.FindLocalPullRequestThreadIds(source.Url, source.ProjectId).Contains(id);
            row.ThreadLinkAction = UiText.T(row.IsLocallyLinked ? "取消当前会话关联" : "关联当前会话");
        }
        catch (DbException) { InspectorGitHubStatus = UiText.T("暂时无法读取本机关联。"); }
    }

    [RelayCommand]
    private void TogglePrThreadLink(PullRequestItemViewModel? row)
    {
        if (row is not { ReviewDraftSource: { ThreadId: { } id } source, ThreadLinkAction.Length: > 0 } ||
            !OwnsInspectorPullRequest(row, source) || PersistentEngine is not { } store) return;
        try
        {
            // Repeat the explicitly presented action, never invert another window's change.
            var linked = !row.IsLocallyLinked;
            if (store.SetLocalPullRequestLink(source.ProjectId, id, source.Url, linked))
            {
                InspectorGitHubStatus = UiText.T(linked ? "已保存本机关联。" : "已移除本机关联。");
                PalettePullRequestLinksChanged?.Invoke();
            }
            RefreshSelectedPullRequestLink(row);
        }
        catch (DbException) { InspectorGitHubStatus = UiText.T("暂时无法保存本机关联。"); }
    }

    internal event Action? PalettePullRequestLinksChanged;

    internal IReadOnlySet<string>? PalettePullRequestThreads(string query)
    {
        if (!query.StartsWith('#') && !query.StartsWith("https://github.com/", StringComparison.Ordinal)) return null;
        try { return PersistentEngine?.FindLocalPullRequestThreadIds(query, CurrentProject?.Id); }
        catch (DbException) { return null; }
    }
}
