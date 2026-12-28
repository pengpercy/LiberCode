using System.Globalization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

// This receipt is display-only, deliberately independent of PR action/draft
// evidence. It is never stored or used to fetch or activate anything.
internal sealed record PrActivityReviewScope(int Request, long Visit, string Project, string? Thread,
    string Directory, string Repository, string Url);

public sealed partial class MainWindowViewModel
{
    private void BindPrActivityReviewScope(PullRequestItemViewModel row, IReadOnlyList<PullRequestDetail> observed,
        string repository, string directory, int request, string? projectId, string? threadId, long visit)
    {
        // Clear/Add and property notifications may reenter a same-checkout
        // navigation during publication. Never mint a new current receipt
        // from an older accepted response, even on the identical repository.
        if (request != _workspaceRequest || visit != ComposerDraftVisit ||
            threadId != ActiveThread?.ThreadId ||
            (row.Model.ActivityReviews is not { Count: > 0 } && row.Model.ActivityTimeline is not { Count: > 0 }) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != projectId ||
            !ProjectWorkspace.PathComparer.Equals(directory, InspectorWorkingDirectory) ||
            row.Model.IssueReferenceRepository is not { } home ||
            repository != "github.com/" + row.Repository ||
            home.AbsoluteUri != "https://" + repository + "/" ||
            row.Url != home.AbsoluteUri + "pull/" + row.Number.ToString(CultureInfo.InvariantCulture) ||
            observed.Count(item => item.Number == row.Number) != 1 ||
            !observed.Any(item => ReferenceEquals(item, row.Model))) return;
        row.ActivityReviewScope = new(request, visit, project.Id, threadId,
            directory, repository, row.Url);
    }

    private bool OwnsPrActivityObservation(PullRequestItemViewModel row) =>
        IsRightPanelOpen && IsPullRequestTab && IsPrActivitySubTab && !_showingOfflinePullRequestList &&
        ReferenceEquals(SelectedPullRequest, row) && row.ActivityReviewScope is { } scope &&
        scope.Request == _workspaceRequest && scope.Visit == ComposerDraftVisit && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        project.Id == scope.Project && ActiveThread?.ThreadId == scope.Thread &&
        ProjectWorkspace.PathComparer.Equals(scope.Directory, InspectorWorkingDirectory) &&
        row.Url == scope.Url && scope.Repository == "github.com/" + row.Repository &&
        InspectorRecentPullRequests.Count(item => item.Number == row.Number) == 1 &&
        InspectorRecentPullRequests.Any(item => ReferenceEquals(item, row));

    private IReadOnlyList<PullRequestCommentItem> CurrentPrActivityReviews(PullRequestItemViewModel row) =>
        OwnsPrActivityObservation(row) ? row.Model.ActivityReviews ?? [] : [];
}
