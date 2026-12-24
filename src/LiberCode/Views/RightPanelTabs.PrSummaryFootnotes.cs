using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private long _prSummaryFootnoteGeneration;

    private void RetirePrSummaryFootnoteScope()
    {
        ++_prSummaryFootnoteGeneration;
        PrSummaryFootnoteBody.SetPrSummaryFootnoteOwner(null);
    }

    private void QueuePrSummaryFootnoteScope()
    {
        // Retire synchronously on every route/mount transition, before a
        // previously captured control can dispatch. Reopening is a new visit
        // even when the same selected immutable model and raw source return.
        RetirePrSummaryFootnoteScope();
        if (!this.IsAttachedToVisualTree() || _workspace is not { } workspace) return;
        var generation = _prSummaryFootnoteGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _prSummaryFootnoteGeneration || !ReferenceEquals(workspace, _workspace)) return;
            var body = PrSummaryFootnoteBody;
            if (workspace.CapturePrSummaryFootnoteScope() is not { } scope)
            {
                // A hidden prior render may still be mounted. On reveal with
                // no valid scope, flush it to ordinary literal presentation.
                body.SetPrSummaryFootnoteOwner(null);
                return;
            }
            bool Owns() => generation == _prSummaryFootnoteGeneration &&
                ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
                this.IsAttachedToVisualTree() && body.IsAttachedToVisualTree() && body.IsEffectivelyVisible &&
                this.IsVisualAncestorOf(body) && TopLevel.GetTopLevel(body) is Window &&
                ReferenceEquals(body.PullRequestDescription, scope.Model) &&
                string.Equals(body.SourceText, scope.Body, StringComparison.Ordinal) &&
                workspace.OwnsPrSummaryFootnoteScope(scope);
            if (Owns()) body.SetPrSummaryFootnoteOwner(Owns);
            else body.SetPrSummaryFootnoteOwner(null);
        }, DispatcherPriority.Loaded);
    }
}
