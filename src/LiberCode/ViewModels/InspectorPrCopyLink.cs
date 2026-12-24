using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Passive copy is restricted to the existing trusted selected-live-row
    // observation. It neither fetches nor grants a new link/action scope.
    internal sealed record PrCopyLinkScope(PullRequestItemViewModel Row, InspectorReviewDraftSource Source,
        PullRequestDetail Model, string Url, long ComposerVisit, long ViewEpoch, int SelectionVisit);

    internal PrCopyLinkScope? CapturePrCopyLinkScope(PullRequestItemViewModel row)
    {
        if (!CanOwnPrCopyLink || row is not { HasVerifiedPrCopyLink: true, ReviewDraftSource: { } source } ||
            !OwnsInspectorPullRequest(row, source)) return null;
        return new(row, source, row.Model, row.Url, ComposerDraftVisit, _pullRequestNumberViewEpoch, _prLocalCheckoutVisit);
    }

    private bool CanOwnPrCopyLink => !IsStaticPreview && !IsImportedPreview && !IsViewingNativeAgent &&
        !_showingOfflinePullRequestList && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        IsRightPanelOpen && IsPullRequestTab && IsPullRequestDetailVisible;

    internal bool OwnsPrCopyLinkScope(PrCopyLinkScope scope) =>
        CanOwnPrCopyLink && ComposerDraftVisit == scope.ComposerVisit &&
        _pullRequestNumberViewEpoch == scope.ViewEpoch && _prLocalCheckoutVisit == scope.SelectionVisit &&
        ReferenceEquals(scope.Row.ReviewDraftSource, scope.Source) && ReferenceEquals(scope.Row.Model, scope.Model) &&
        scope.Row.HasVerifiedPrCopyLink && string.Equals(scope.Row.Url, scope.Url, StringComparison.Ordinal) &&
        OwnsInspectorPullRequest(scope.Row, scope.Source);
}
