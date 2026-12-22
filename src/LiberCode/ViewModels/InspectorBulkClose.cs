using System.Data.Common;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record InspectorBulkCloseOffer(string Owner, string Checkout, long Visit, InspectorTab Anchor,
        string[] OrderedPanels, string[] Targets, bool ToRight);

    internal InspectorBulkCloseOffer? CaptureInspectorBulkClose(InspectorTab anchor, bool toRight)
    {
        if (!CanCloseOwnedInspectorTabs() || LocalPanelOwner is not { } owner ||
            !InspectorTabs.Any(item => ReferenceEquals(item, anchor))) return null;
        var order = InspectorTabs.Select(item => item.Id).ToArray();
        if (!_panelOrder.SequenceEqual(order)) return null;
        var position = Array.IndexOf(order, anchor.Id);
        if (position < 0) return null;
        var targets = toRight ? order.Skip(position + 1).ToArray() : order.Where(id => id != anchor.Id).ToArray();
        if (!CanCloseExactSet(targets)) return null;
        return new(owner, InspectorWorkingDirectory, ComposerDraftVisit, anchor, order, targets, toRight);
    }

    private bool CanCloseOwnedInspectorTabs() =>
        !IsStaticPreview && !IsImportedPreview && !IsOrchestrationClosing && CanWriteMainConversation &&
        PersistentEngine is not null && IsRightPanelOpen && !IsOverlayOpen && !IsSettingsOpen &&
        ActiveThread is { ImportedConversation: null, LocalSideChatParentId: null } thread &&
        thread.ProjectId == CurrentProject?.Id && IsAvailableLocalThread(thread);

    private bool CanCloseExactSet(string[] targets) =>
        targets.Length is > 0 and <= 2 && targets.Distinct(StringComparer.Ordinal).Count() == targets.Length &&
        targets.All(target => target switch
        {
            "Files" => !IsInspectorTextEditing && !HasSourceLineReview && !HasSourceRangeReviewTextForm,
            "Diff" => !IsDiffLoading,
            _ => false
        });

    internal bool CloseCapturedInspectorTabs(InspectorBulkCloseOffer offer)
    {
        if (PersistentEngine is not { } store || CaptureInspectorBulkClose(offer.Anchor, offer.ToRight) is not { } latest ||
            latest.Owner != offer.Owner || latest.Visit != offer.Visit ||
            !ProjectWorkspace.PathComparer.Equals(latest.Checkout, offer.Checkout) ||
            !latest.OrderedPanels.SequenceEqual(offer.OrderedPanels) ||
            !latest.Targets.SequenceEqual(offer.Targets)) return false;
        try
        {
            // Confirm the complete eligible set and persist its order once,
            // before making any visible tab change. No editor flush or task
            // interruption is part of this gesture.
            if (store.RecordInspectorPanelBatchClose(offer.Owner, offer.Targets) is not { } saved) return false;
            SetClosedPullRequestView(null);
            _closedInspectorHistory = saved;
            foreach (var target in offer.Targets) _panelOrder.Remove(target);
            if (offer.Targets.Contains(ActiveRightPanelTab, StringComparer.Ordinal))
                ActiveRightPanelTab = offer.Anchor.Id;
            else
                RefreshInspectorTabs();
            OnPropertyChanged(nameof(CanReopenClosedInspectorTab));
            return true;
        }
        catch (DbException)
        {
            PreviewFeedback = UiText.T("无法记录批量关闭，标签未改动。");
            return false;
        }
    }
}
