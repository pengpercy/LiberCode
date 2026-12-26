using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Session-only observation for passive presentation. Never used by a PR
    // action, provider request, expected-head pin or persisted authorization.
    private sealed record PrSeenHeadScope(string Project, string Checkout,
        ComposerPullRequestMatches.Identity Identity, string Url);
    private PrSeenHeadScope? _prSeenHeadScope;
    private string? _prFirstSeenHead;
    private string? _prSeenHeadNotice;

    public string? PrSeenHeadNotice
    {
        get => _prSeenHeadNotice;
        private set
        {
            if (SetProperty(ref _prSeenHeadNotice, value))
                OnPropertyChanged(nameof(HasPrSeenHeadNotice));
        }
    }

    public bool HasPrSeenHeadNotice => PrSeenHeadNotice is not null;

    private void HidePrSeenHeadNotice() => PrSeenHeadNotice = null;

    private void ResetPrSeenHead()
    {
        _prSeenHeadScope = null;
        _prFirstSeenHead = null;
        HidePrSeenHeadNotice();
    }

    private void RetirePrSeenHeadForExplicitSelection(PullRequestItemViewModel row)
    {
        // Explicitly visiting another displayed detail ends the old visit even
        // when the new detail has no eligible head observation. In contrast, a
        // failed/missing async read does not represent a new user visit.
        if (_prSeenHeadScope is { } previous && (previous.Project != CurrentProject?.Id ||
            !ProjectWorkspace.PathComparer.Equals(previous.Checkout, InspectorWorkingDirectory) ||
            previous.Identity.Number != row.Number || previous.Url != row.Url ||
            !previous.Identity.Repository.Path.Equals(row.Repository, StringComparison.OrdinalIgnoreCase)))
            ResetPrSeenHead();
    }

    private static void BindPrSeenHeadObservation(PullRequestItemViewModel row,
        IReadOnlyList<PullRequestDetail> rawSnapshot)
    {
        // The native list projection deduplicates rows for presentation.
        // Count the original successful observations, before that filtering,
        // so a duplicated/aliased PR receipt can never seize the seen latch.
        row.HasUnambiguousPrSeenHeadObservation = rawSnapshot.Count <= 20 &&
            row.PaletteObservation is { } owner &&
            rawSnapshot.Count(item => item.Number == owner.Key.Number) == 1 &&
            rawSnapshot.Count(item => ComposerPullRequestMatches.FromRepositorySnapshot(
                owner.Key.Repository, item)?.Key == owner.Key) == 1;
    }

    private void ObservePrSeenHead(PullRequestItemViewModel? row)
    {
        HidePrSeenHeadNotice();
        // Only the live, exact selected PR in the currently open local
        // inspector can capture a head. Offline, missing, stale and ambiguous
        // observations cannot change a visit's retained first settled head.
        if (!IsRightPanelOpen || !IsPullRequestTab || _showingOfflinePullRequestList ||
            row is null || !ReferenceEquals(row, SelectedPullRequest) ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            !row.HasUnambiguousPrSeenHeadObservation || row.PaletteObservation is not { } observation ||
            observation.Request != _workspaceRequest || observation.ProjectId != project.Id ||
            !ProjectWorkspace.PathComparer.Equals(observation.Directory, InspectorWorkingDirectory) ||
            observation.Key.Repository.Host != "github.com" ||
            !InspectorRecentPullRequests.Contains(row) ||
            ComposerPullRequestMatches.FromRepositorySnapshot(observation.Key.Repository, row.Model)?.Key != observation.Key ||
            InspectorRecentPullRequests.Any(other => !ReferenceEquals(other, row) &&
                other.PaletteObservation is { } otherOwner && otherOwner.Request == observation.Request &&
                otherOwner.ProjectId == observation.ProjectId && otherOwner.Key == observation.Key &&
                ProjectWorkspace.PathComparer.Equals(otherOwner.Directory, observation.Directory)))
            return;
        var scope = new PrSeenHeadScope(project.Id, observation.Directory, observation.Key, row.Url);
        if (_prSeenHeadScope is not { } previous || previous.Project != scope.Project ||
            previous.Identity != scope.Identity || previous.Url != scope.Url ||
            !ProjectWorkspace.PathComparer.Equals(previous.Checkout, scope.Checkout))
        {
            _prSeenHeadScope = scope;
            _prFirstSeenHead = null;
        }
        if (!row.Model.IsObservedOpenForDisplay || row.Model.HeadObject is not { Length: 40 or 64 } objectId ||
            !objectId.All(char.IsAsciiHexDigit) || objectId.All(ch => ch == '0'))
            return;
        var head = objectId.ToLowerInvariant();
        _prFirstSeenHead ??= head;
        if (_prFirstSeenHead != head)
            PrSeenHeadNotice = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                UiText.T("有新提交。首次查看的提交：{0}。"), _prFirstSeenHead[..7]);
    }
}
