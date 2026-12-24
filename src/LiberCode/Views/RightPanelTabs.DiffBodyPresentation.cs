using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const int DiffBodiesPerLayout = 4;
    private object? _diffBodyPass;

    private void WireDiffBodyPresentation()
    {
        // One layout observer for the actual Changes viewport, independent of
        // file rows, binding redraws and refreshed callback identities.
        InspectorDiffScroll.LayoutUpdated += (_, _) => QueueDiffBodyPass();
        // A scroll-only viewport shift may move containers without another
        // arrange. Use the same reservation and recheck actual bounds at work.
        InspectorDiffScroll.ScrollChanged += (_, change) =>
        {
            if (ReferenceEquals(change.Source, InspectorDiffScroll) && change.OffsetDelta.Y != 0) QueueDiffBodyPass();
        };
        DetachedFromVisualTree += (_, _) => RetireDiffBodyPass();
        DataContextChanged += (_, _) => RetireDiffBodyPass();
    }

    private void RetireDiffBodyPass()
    {
        _diffBodyPass = null;
        DiffBodyLoadingStatus.IsVisible = false;
    }

    private bool IsCurrentDiffViewport(MainWindowViewModel owner, MainWindowViewModel.DiffReadingScope scope,
        long visit, string compareRef, int frameRequest) =>
        ReferenceEquals(_workspace, owner) && owner.CurrentDiffReadingScope == scope &&
        owner.ComposerDraftVisit == visit && owner.DiffCompareRef == compareRef &&
        owner.CurrentDiffBodyFrameRequest == frameRequest &&
        InspectorDiffScroll.IsEffectivelyVisible && InspectorDiffScroll.IsAttachedToVisualTree() &&
        DiffReviewFileList.IsEffectivelyVisible;

    private void QueueDiffBodyPass()
    {
        if (_diffBodyPass is not null || _workspace is not
                { CurrentDiffReadingScope: { } scope, CurrentDiffBodyFrameRequest: { } frameRequest } owner) return;
        var visit = owner.ComposerDraftVisit;
        var compareRef = owner.DiffCompareRef;
        if (!IsCurrentDiffViewport(owner, scope, visit, compareRef, frameRequest) || !FindInRangeDiffBodies(owner).Any()) return;
        var pass = _diffBodyPass = new object();
        DiffBodyLoadingStatus.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_diffBodyPass, pass)) return;
            try
            {
                if (!IsCurrentDiffViewport(owner, scope, visit, compareRef, frameRequest)) return;
                // Re-observe actual arranged containers before doing work:
                // geometry, filters or the patch may have changed while queued.
                var batch = FindInRangeDiffBodies(owner).Take(DiffBodiesPerLayout).ToArray();
                foreach (var body in batch)
                {
                    if (!ReferenceEquals(_diffBodyPass, pass) ||
                        !IsCurrentDiffViewport(owner, scope, visit, compareRef, frameRequest)) break;
                    if (owner.InspectorDiffFiles.Contains(body)) body.PresentDiffBody();
                }
                // Rows change the viewport's content extent; the next actual
                // layout can request another batch only if still in range.
            }
            finally
            {
                if (ReferenceEquals(_diffBodyPass, pass)) RetireDiffBodyPass();
            }
        }, DispatcherPriority.Background);
    }

    private IEnumerable<DiffFileGroupViewModel> FindInRangeDiffBodies(MainWindowViewModel owner)
    {
        if (DiffReviewFileList.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault() is not
                { IsArrangeValid: true } viewport || viewport.Bounds.Height <= 0) yield break;
        var rows = owner.ReviewDiffFiles;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (!row.IsDiffBodyPresentationPending ||
                DiffReviewFileList.ContainerFromIndex(index) is not { IsArrangeValid: true, IsEffectivelyVisible: true } container ||
                !ReferenceEquals(container.DataContext, row) || container.Bounds.Height <= 0 ||
                container.TranslatePoint(default(Point), viewport) is not { } point ||
                point.Y >= viewport.Bounds.Height || point.Y + container.Bounds.Height <= 0) continue;
            yield return row;
        }
    }
}
