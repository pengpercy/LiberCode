using CommunityToolkit.Mvvm.Input;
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

    // A one-shot, presentation-only acknowledgement of the exact head which
    // the reader was shown. It grants no merge/review/checkout authority.
    private sealed record PrSeenHeadReload(PrSeenHeadScope Scope, PullRequestItemViewModel Source,
        string Baseline, string Target, int Request, string? Thread, long Visit);
    private PrSeenHeadReload? _prSeenHeadReload;
    public bool IsPrSeenHeadReloadPending => _prSeenHeadReload is not null;

    private void SetPrSeenHeadReload(PrSeenHeadReload? value)
    {
        if (ReferenceEquals(_prSeenHeadReload, value)) return;
        _prSeenHeadReload = value;
        OnPropertyChanged(nameof(IsPrSeenHeadReloadPending));
    }

    private static bool SamePrSeenHeadScope(PrSeenHeadScope left, PrSeenHeadScope right) =>
        left.Project == right.Project && left.Identity == right.Identity && left.Url == right.Url &&
        ProjectWorkspace.PathComparer.Equals(left.Checkout, right.Checkout);

    private bool OwnsPrSeenHeadReload(PrSeenHeadReload reload, int request) =>
        ReferenceEquals(_prSeenHeadReload, reload) && request == _workspaceRequest &&
        !IsStaticPreview && IsRightPanelOpen && IsPullRequestTab &&
        CurrentProject is { IsRemote: false, IsArchived: false } project &&
        project.Id == reload.Scope.Project && ActiveThread?.ThreadId == reload.Thread &&
        ComposerDraftVisit == reload.Visit &&
        ProjectWorkspace.PathComparer.Equals(reload.Scope.Checkout, InspectorWorkingDirectory) &&
        _prSeenHeadScope is { } scope && SamePrSeenHeadScope(scope, reload.Scope) &&
        _prFirstSeenHead == reload.Baseline;

    [RelayCommand]
    private void LoadPrSeenHeadCommits(PullRequestItemViewModel? row)
    {
        if (_prSeenHeadReload is not null || !HasPrSeenHeadNotice ||
            !TryPrSeenHeadScope(row, out var scope) || PrSeenHeadObject(row!) is not { } target ||
            _prSeenHeadScope is not { } previous || !SamePrSeenHeadScope(scope, previous) ||
            _prFirstSeenHead is not { } baseline || baseline == target) return;
        var reload = new PrSeenHeadReload(scope, row!, baseline, target, _workspaceRequest + 1,
            ActiveThread?.ThreadId, ComposerDraftVisit);
        SetPrSeenHeadReload(reload);
        _ = RefreshLiveInspectorCore(reload);
    }

    private bool OwnsPrSeenHeadReloadSource(PrSeenHeadReload reload, int request) =>
        OwnsPrSeenHeadReload(reload, request) && ReferenceEquals(SelectedPullRequest, reload.Source);

    private bool CanStartPrSeenHeadReload(PrSeenHeadReload reload) =>
        OwnsPrSeenHeadReloadSource(reload, reload.Request - 1) &&
        TryPrSeenHeadScope(reload.Source, out var source) && SamePrSeenHeadScope(source, reload.Scope) &&
        PrSeenHeadObject(reload.Source) == reload.Target && HasPrSeenHeadNotice;

    private void CompletePrSeenHeadReload(PrSeenHeadReload? reload, int request, bool successful)
    {
        if (reload is null || !ReferenceEquals(_prSeenHeadReload, reload)) return;
        if (successful && request == reload.Request && OwnsPrSeenHeadReload(reload, request) &&
            SelectedPullRequest is { } row && !ReferenceEquals(row, reload.Source) &&
            TryPrSeenHeadScope(row, out var current) && SamePrSeenHeadScope(current, reload.Scope) &&
            PrSeenHeadObject(row) == reload.Target)
        {
            // Only a new, successful exact observation of the advertised
            // target can advance the baseline. Different newer heads do not.
            _prFirstSeenHead = reload.Target;
            HidePrSeenHeadNotice();
        }
        if (ReferenceEquals(_prSeenHeadReload, reload)) SetPrSeenHeadReload(null);
    }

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
        SetPrSeenHeadReload(null);
    }

    private void RetirePrSeenHeadForExplicitSelection(PullRequestItemViewModel row)
    {
        SetPrSeenHeadReload(null);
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

    private bool TryPrSeenHeadScope(PullRequestItemViewModel? row, out PrSeenHeadScope scope)
    {
        scope = null!;
        // Only the live, exact selected PR in the currently open local
        // inspector can capture a head. Offline, missing, stale and ambiguous
        // observations cannot change a visit's retained first settled head.
        if (IsStaticPreview || !IsRightPanelOpen || !IsPullRequestTab || _showingOfflinePullRequestList ||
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
            return false;
        scope = new PrSeenHeadScope(project.Id, observation.Directory, observation.Key, row.Url);
        return true;
    }

    private static string? PrSeenHeadObject(PullRequestItemViewModel row) =>
        row.Model.IsObservedOpenForDisplay && row.Model.HeadObject is { Length: 40 or 64 } objectId &&
        objectId.All(char.IsAsciiHexDigit) && !objectId.All(ch => ch == '0')
            ? objectId.ToLowerInvariant() : null;

    private void ObservePrSeenHead(PullRequestItemViewModel? row)
    {
        HidePrSeenHeadNotice();
        if (!TryPrSeenHeadScope(row, out var scope)) return;
        if (_prSeenHeadScope is not { } previous || !SamePrSeenHeadScope(previous, scope))
        {
            _prSeenHeadScope = scope;
            _prFirstSeenHead = null;
        }
        if (PrSeenHeadObject(row!) is not { } head) return;
        _prFirstSeenHead ??= head;
        if (_prFirstSeenHead != head)
            PrSeenHeadNotice = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                UiText.T("有新提交。首次查看的提交：{0}。"), _prFirstSeenHead[..7]);
    }
}
