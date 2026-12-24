using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void CopyInspectorDelimitedCell(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            !ReferenceEquals(button, InspectorDelimitedCopyCell) ||
            _workspace is not { } workspace || workspace.ActiveInspectorFile is not { } file ||
            workspace.InspectorDelimitedGridSheet is not { } sheet ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true, IsActive: true } window ||
            window.Clipboard is not { } clipboard)
            return;

        // Only the current decoded table's selected cached value participates.
        // No pathname, raw source, reparsing, or range extraction is needed.
        var visit = workspace.ComposerDraftVisit;
        var checkout = workspace.InspectorViewportCheckout;
        var address = InspectorDelimitedGrid.SelectedAddress;
        var value = InspectorDelimitedGrid.SelectedValue;
        bool Current() =>
            ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            workspace is { IsRightPanelOpen: true, IsFilesTab: true, IsFileViewerVisible: true,
                IsInspectorDelimitedGridVisible: true, IsInspectorTextEditing: false,
                IsViewingNativeAgent: false, IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } &&
            ReferenceEquals(workspace.ActiveInspectorFile, file) &&
            workspace.ComposerDraftVisit == visit &&
            string.Equals(workspace.InspectorViewportCheckout, checkout, StringComparison.Ordinal) &&
            ReferenceEquals(workspace.InspectorDelimitedGridSheet, sheet) &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && window.IsVisible && window.IsActive &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(InspectorDelimitedGrid), window) &&
            ReferenceEquals(button.DataContext, workspace) && ReferenceEquals(InspectorDelimitedGrid.DataContext, workspace) &&
            button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            this.IsVisualAncestorOf(button) && this.IsVisualAncestorOf(InspectorDelimitedGrid) &&
            InspectorDelimitedGrid.IsAttachedToVisualTree() && InspectorDelimitedGrid.IsEffectivelyVisible &&
            ReferenceEquals(InspectorDelimitedGrid.Sheet, sheet) && address.Length != 0 &&
            InspectorDelimitedGrid.CanCopyCell && InspectorDelimitedGrid.OwnsSelection(sheet) &&
            string.Equals(InspectorDelimitedGrid.SelectedAddress, address, StringComparison.Ordinal) &&
            string.Equals(InspectorDelimitedGrid.SelectedValue, value, StringComparison.Ordinal) &&
            ReferenceEquals(window.Clipboard, clipboard);

        if (!Current()) return;
        args.Handled = true;

        // NotifyStart may synchronously supersede another read or change view
        // ownership. Revalidate the exact same cell after that notification,
        // immediately before clipboard handoff. A denied/stale write has no
        // success UI, and a completed platform write is not replayed.
        await WindowClipboardWrites.For(window).TryCopyTextAsync(value, async literal =>
        {
            if (Current()) await clipboard.SetTextAsync(literal);
        });
    }
}
