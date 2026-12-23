using System.Data.Common;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record PrLinkedThreadSummaryOwner(PullRequestItemViewModel Row,
        InspectorReviewDraftSource Source, long Visit, long Epoch);

    private PrLinkedThreadSummaryOwner? _prLinkedThreadSummaryOwner;
    private LocalPullRequestLinkedThreadSummaries _prLinkedThreadSummary = new([], false);
    public IReadOnlyList<LocalPullRequestLinkedThreadSummary> PrLinkedThreadSummaries => _prLinkedThreadSummary.Threads;
    public bool HasPrLinkedThreadSummaries => PrLinkedThreadSummaries.Count > 0 || HasMorePrLinkedThreadSummaries;
    public bool HasMorePrLinkedThreadSummaries => _prLinkedThreadSummary.HasMore;

    private PrLinkedThreadSummaryOwner? CapturePrLinkedThreadSummaryOwner(PullRequestItemViewModel? row)
    {
        if (IsStaticPreview || IsImportedPreview || IsViewingNativeAgent || _showingOfflinePullRequestList ||
            ActiveThread is not { LocalSideChatParentId: null, ImportedConversation: null } ||
            row?.ReviewDraftSource is not { } source || !OwnsInspectorPullRequest(row, source))
            return null;
        return new(row, source, ComposerDraftVisit, _pullRequestNumberViewEpoch);
    }

    private bool OwnsPrLinkedThreadSummary(PrLinkedThreadSummaryOwner owner) =>
        ReferenceEquals(owner.Row.ReviewDraftSource, owner.Source) &&
        owner == CapturePrLinkedThreadSummaryOwner(owner.Row);

    private void SetPrLinkedThreadSummaries(LocalPullRequestLinkedThreadSummaries summary)
    {
        if (_prLinkedThreadSummary.HasMore == summary.HasMore &&
            _prLinkedThreadSummary.Threads.SequenceEqual(summary.Threads)) return;
        _prLinkedThreadSummary = summary;
        OnPropertyChanged(nameof(PrLinkedThreadSummaries));
        OnPropertyChanged(nameof(HasPrLinkedThreadSummaries));
        OnPropertyChanged(nameof(HasMorePrLinkedThreadSummaries));
    }

    private void ClearPrLinkedThreadSummaries()
    {
        _prLinkedThreadSummaryOwner = null;
        SetPrLinkedThreadSummaries(new([], false));
    }

    private void RefreshPrLinkedThreadSummaries(PullRequestItemViewModel? row)
    {
        ClearPrLinkedThreadSummaries();
        if (CapturePrLinkedThreadSummaryOwner(row) is not { } owner || PersistentEngine is not { } store) return;
        try
        {
            // Snapshot only the exact selected local PR's small passive rows.
            // Do not rebind the selection, invoke a link action or fetch a provider.
            var summary = store.ReadLocalPullRequestLinkedThreadSummaries(owner.Source.ProjectId, owner.Source.Url);
            if (!OwnsPrLinkedThreadSummary(owner)) return;
            _prLinkedThreadSummaryOwner = owner;
            // Also honor the current local sidebar concealment even if its
            // settings write just failed or membership is temporarily unknown.
            if (_sidebarHiddenTags.Length > 0)
                summary = summary with { Threads = summary.Threads.Where(thread => !IsHiddenBySidebarTags(thread.ThreadId)).ToArray() };
            SetPrLinkedThreadSummaries(summary);
        }
        catch (DbException) { ClearPrLinkedThreadSummaries(); }
    }

    private void RetireStalePrLinkedThreadSummaries()
    {
        if (_prLinkedThreadSummaryOwner is { } owner && !OwnsPrLinkedThreadSummary(owner))
            ClearPrLinkedThreadSummaries();
    }
}
