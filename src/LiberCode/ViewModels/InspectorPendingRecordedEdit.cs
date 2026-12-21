using System.Collections.Specialized;
using System.ComponentModel;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

// This target is only a selection intent. It deliberately contains no patch,
// file reference, Git entry, navigation callback, or staged action.
public sealed class PendingRecordedEditReview
{
    internal PendingRecordedEditReview(ChatTurnViewModel turn, TurnActivityViewModel row,
        PendingRecordedEditOffer offer, string projectId, long visit)
    {
        Turn = turn;
        Row = row;
        Offer = offer;
        ProjectId = projectId;
        Visit = visit;
    }

    internal ChatTurnViewModel Turn { get; }
    internal TurnActivityViewModel Row { get; }
    internal PendingRecordedEditOffer Offer { get; }
    internal string ProjectId { get; }
    internal long Visit { get; }
    public string Label => Offer.Label;
}

public sealed partial class MainWindowViewModel
{
    private PendingRecordedEditReview? _pendingRecordedReview;
    public PendingRecordedEditReview? PendingRecordedReview => _pendingRecordedReview;

    private bool OwnsPendingRecordedScope(PendingRecordedEditReview pending) =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
        ActiveThread is { ImportedConversation: null } thread && thread.ThreadId == pending.Offer.Target.ThreadId &&
        thread.ProjectId == pending.ProjectId && !_archivedThreads.Contains(thread.ThreadId) &&
        _delegations.FindByChild(thread.ThreadId) is null &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == pending.ProjectId &&
        InspectorWorkingDirectory == pending.Offer.Root && ComposerDraftVisit == pending.Visit &&
        pending.Turn.IsLive && !pending.Turn.IsReadOnlyConversation && !pending.Turn.Record.IsInherited &&
        pending.Turn.Record.TurnId == pending.Offer.Target.RunId && ActiveTurns.Contains(pending.Turn);

    private static bool OwnsPendingRecordedRow(PendingRecordedEditReview pending) =>
        pending.Row.Item.Id == pending.Offer.LocalRowId && ReferenceEquals(pending.Row.PendingRecordedOffer, pending.Offer) &&
        pending.Turn.VisibleActivities.Contains(pending.Row) &&
        pending.Turn.VisibleActivities.Count(row => row.Item.Id == pending.Offer.LocalRowId) == 1;

    internal async Task AwaitRecordedEditAsync(ChatTurnViewModel turn, TurnActivityViewModel row, Func<bool> mounted)
    {
        if (!mounted() || !row.ShowActivityDetails || !row.CanAwaitRecordedEdit || IsDiffHunkBusy ||
            ActiveThread is not { } thread || row.PendingRecordedOffer is not { } offer) return;
        var pending = new PendingRecordedEditReview(turn, row, offer, thread.ProjectId, ComposerDraftVisit);
        if (!OwnsPendingRecordedScope(pending) || !OwnsPendingRecordedRow(pending)) return;
        var next = _inspectorOpenFileRequest + 1;
        if (!await SelectInspectorTabFromUserAsync("Diff")) return;
        if (!mounted() || !row.ShowActivityDetails || _inspectorOpenFileRequest != next || !IsRightPanelOpen ||
            !IsDiffTab || IsDiffHunkBusy || !OwnsPendingRecordedScope(pending) || !OwnsPendingRecordedRow(pending)) return;
        CancelDeferredDiffReveal();
        SetPendingRecordedReview(pending);
    }

    private void SetPendingRecordedReview(PendingRecordedEditReview? pending)
    {
        if (ReferenceEquals(_pendingRecordedReview, pending)) return;
        if (_pendingRecordedReview is { } prior)
        {
            prior.Turn.PendingRecordedEditSettled -= AcceptPendingRecordedCompletion;
            prior.Turn.PropertyChanged -= PendingRecordedTurnChanged;
            ActiveTurns.CollectionChanged -= PendingRecordedTurnsChanged;
        }
        _pendingRecordedReview = pending;
        if (pending is not null)
        {
            pending.Turn.PendingRecordedEditSettled += AcceptPendingRecordedCompletion;
            pending.Turn.PropertyChanged += PendingRecordedTurnChanged;
            ActiveTurns.CollectionChanged += PendingRecordedTurnsChanged;
        }
        OnPropertyChanged(nameof(PendingRecordedReview));
        if (pending is not null) CloseCommittedBranchChanges();
        OnPropertyChanged(nameof(ShowsWorkspaceDiff));
    }

    private void PendingRecordedTurnsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RevalidateRecordedEdit();

    private void PendingRecordedTurnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatTurnViewModel.IsLive) or nameof(ChatTurnViewModel.Record))
            RevalidateRecordedEdit();
    }

    private void AcceptPendingRecordedCompletion(TurnActivityViewModel row, PendingRecordedEditOffer offer,
        LiveRecordedEditTarget completion)
    {
        if (PendingRecordedReview is not { } pending || !ReferenceEquals(pending.Row, row) ||
            !ReferenceEquals(offer, pending.Offer) || !IsRightPanelOpen || !IsDiffTab ||
            !OwnsPendingRecordedScope(pending) || !OwnsPendingRecordedRow(pending)) return;
        if (completion.Revision != "live" && (completion with { Revision = "live" }) == offer.Target &&
            row.RecordedSource is { } source &&
            source.Root == offer.Root && source.Label == offer.Label && row.HasRecordedEdit)
        {
            var review = new RecordedEditReview(pending.Turn, row, source, offer.Target.ThreadId, pending.ProjectId,
                pending.Visit, completion);
            if (review.Lines.Count > 0 && OwnsRecordedEdit(review))
            {
                SetRecordedReview(review);
                return;
            }
        }
        // A failed/unsupported edit must not leave an indefinitely waiting panel.
        SetPendingRecordedReview(null);
    }

    internal void ReturnFromPendingRecordedEdit(PendingRecordedEditReview pending)
    {
        if (ReferenceEquals(PendingRecordedReview, pending)) SetPendingRecordedReview(null);
    }
}
