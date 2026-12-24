using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void CopyInspectorXlsxRange(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            !ReferenceEquals(button, InspectorXlsxCopyRange) ||
            _workspace is not { } workspace || workspace.ActiveInspectorFile is not { } file ||
            InspectorXlsxGrid.CaptureRangeCopy() is not { } copy ||
            workspace.CaptureInspectorXlsxRangeOwner(copy.Sheet) is not { } owner ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true, IsActive: true } window ||
            window.Clipboard is not { } clipboard) return;
        var visit = workspace.ComposerDraftVisit;
        var checkout = workspace.InspectorViewportCheckout;

        bool Current() =>
            ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            workspace is { IsRightPanelOpen: true, IsFilesTab: true, IsFileViewerVisible: true,
                IsInspectorXlsxGridVisible: true, IsInspectorTextEditing: false,
                IsViewingNativeAgent: false, IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } &&
            ReferenceEquals(workspace.ActiveInspectorFile, file) && workspace.ComposerDraftVisit == visit &&
            string.Equals(workspace.InspectorViewportCheckout, checkout, StringComparison.Ordinal) &&
            ReferenceEquals(workspace.CaptureInspectorXlsxRangeOwner(copy.Sheet), owner) &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && window.IsVisible && window.IsActive &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(InspectorXlsxGrid), window) &&
            ReferenceEquals(button.DataContext, workspace) && ReferenceEquals(InspectorXlsxGrid.DataContext, workspace) &&
            button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            this.IsVisualAncestorOf(button) && this.IsVisualAncestorOf(InspectorXlsxGrid) &&
            InspectorXlsxGrid.IsAttachedToVisualTree() && InspectorXlsxGrid.OwnsRangeCopy(copy) &&
            ReferenceEquals(window.Clipboard, clipboard);

        if (!Current()) return;
        args.Handled = true;
        // Recheck after the observer's synchronous notification. The snapshot
        // identity prevents even an equal-valued reselection from authorizing
        // a stale click. Copy is never replayed once the platform takes it.
        await WindowClipboardWrites.For(window).TryCopyTextAsync(copy.Text, async literal =>
        {
            if (!Current()) throw new OperationCanceledException();
            await clipboard.SetTextAsync(literal);
        });
    }
}
