using LiberCode.Core.Integrations;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Read-only native navigation within the selected, already-loaded description.
    // No read/fetch/action or provider authority is conferred by this scope.
    internal sealed record PrSummaryFootnoteScope(PullRequestItemViewModel Row, InspectorReviewDraftSource Source,
        PullRequestDetail Model, string Body, long Visit, long ViewEpoch);

    internal PrSummaryFootnoteScope? CapturePrSummaryFootnoteScope()
    {
        if (!CanOwnPrSummaryFootnotes ||
            SelectedPullRequest is not { ReviewDraftSource: { } source } row ||
            row.Model.Body is not { Length: > 0 } body || (!body.Contains("[^", StringComparison.Ordinal) && !body.StartsWith("<!-- ", StringComparison.Ordinal)) ||
            !OwnsInspectorPullRequest(row, source))
            return null;
        return new(row, source, row.Model, body, ComposerDraftVisit, _pullRequestNumberViewEpoch);
    }

    private bool CanOwnPrSummaryFootnotes => !IsStaticPreview && !IsImportedPreview && !IsViewingNativeAgent &&
        !_showingOfflinePullRequestList && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        IsRightPanelOpen && IsPullRequestTab && IsPrSummarySubTab && IsPrDescriptionExpanded;

    internal bool OwnsPrSummaryFootnoteScope(PrSummaryFootnoteScope scope) =>
        CanOwnPrSummaryFootnotes && ComposerDraftVisit == scope.Visit && _pullRequestNumberViewEpoch == scope.ViewEpoch &&
        ReferenceEquals(scope.Row.ReviewDraftSource, scope.Source) && ReferenceEquals(scope.Row.Model, scope.Model) &&
        string.Equals(scope.Model.Body, scope.Body, StringComparison.Ordinal) &&
        OwnsInspectorPullRequest(scope.Row, scope.Source);
}
