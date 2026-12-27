using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void CopyInspectorXlsxRange(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) await CopyInspectorXlsxRangeAsync(button, args, null);
    }

    private async void CopyInspectorOdsWholeSheet(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) await CopyInspectorXlsxRangeAsync(button, args, null, wholeSheet: true);
    }

    private async void CopyInspectorXlsxRangeKey(object? sender, KeyEventArgs args)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Handled || args.Key != Key.C || args.KeyModifiers != primary ||
            args.Source is not InputElement { IsFocused: true } focused ||
            !(ReferenceEquals(focused, InspectorXlsxGrid) || focused is Button cell &&
              cell.Classes.Contains("xlsxGridCell") && InspectorXlsxGrid.IsVisualAncestorOf(cell))) return;
        if (InspectorXlsxGrid.CaptureWholeSheetCopy() is not null)
            await CopyInspectorXlsxRangeAsync(InspectorOdsCopyWholeSheet, args, focused, wholeSheet: true);
        else if (InspectorXlsxGrid.CanCopyCell && _workspace is { } workspace &&
            InspectorXlsxGrid.Sheet is { } sheet && workspace.CaptureInspectorXlsxRangeOwner(sheet) is { } keyboardWorkbook)
            // Only a complete currently mounted XLSX admits this new route.
            // ODS keeps its distinct deliberate whole-sheet shortcut and
            // existing explicit single-cell button.
            await CopyInspectorXlsxCellAsync(InspectorXlsxCopyCell, args, focused, keyboardWorkbook);
        else await CopyInspectorXlsxRangeAsync(InspectorXlsxCopyRange, args, focused);
    }

    private async void CopyInspectorXlsxCell(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) await CopyInspectorXlsxCellAsync(button, args, null);
    }

    private async Task CopyInspectorXlsxCellAsync(Button button, RoutedEventArgs args, InputElement? keyboardFocus,
        object? keyboardWorkbook = null)
    {
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
            !ReferenceEquals(button, InspectorXlsxCopyCell) || _workspace is not { } workspace ||
            workspace.ActiveInspectorFile is not { } file || workspace.InspectorXlsxGridSheet is not { } sheet ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true, IsActive: true } window ||
            window.Clipboard is not { } clipboard)
            return;

        var visit = workspace.ComposerDraftVisit;
        var checkout = workspace.InspectorViewportCheckout;
        var address = InspectorXlsxGrid.SelectedAddress;
        var value = InspectorXlsxGrid.SelectedValue;
        var cellVisit = InspectorXlsxGrid.CellSelectionVisit;
        bool Current() =>
            ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            workspace is { IsRightPanelOpen: true, IsFilesTab: true, IsFileViewerVisible: true,
                IsInspectorXlsxGridVisible: true, IsInspectorTextEditing: false,
                IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } &&
            ReferenceEquals(workspace.ActiveInspectorFile, file) && workspace.ComposerDraftVisit == visit &&
            string.Equals(workspace.InspectorViewportCheckout, checkout, StringComparison.Ordinal) &&
            ReferenceEquals(workspace.InspectorXlsxGridSheet, sheet) &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && window.IsVisible && window.IsActive &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(InspectorXlsxGrid), window) &&
            ReferenceEquals(button.DataContext, workspace) && ReferenceEquals(InspectorXlsxGrid.DataContext, workspace) &&
            button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            this.IsVisualAncestorOf(button) && this.IsVisualAncestorOf(InspectorXlsxGrid) &&
            InspectorXlsxGrid.IsAttachedToVisualTree() && InspectorXlsxGrid.IsEffectivelyVisible &&
            InspectorXlsxGrid.IsEffectivelyEnabled && ReferenceEquals(InspectorXlsxGrid.Sheet, sheet) &&
            InspectorXlsxGrid.OwnsCellCopy(sheet, cellVisit, address, value) &&
            ReferenceEquals(window.Clipboard, clipboard) &&
            // Files may be remounted while a native-agent side identity
            // remains selected. Preserve the existing explicit Copy button;
            // the new keyboard authority is intentionally narrower.
            (keyboardFocus is null || !workspace.IsViewingNativeAgent && keyboardWorkbook is not null &&
                ReferenceEquals(workspace.CaptureInspectorXlsxRangeOwner(sheet), keyboardWorkbook) &&
                keyboardFocus.IsFocused && keyboardFocus.IsEffectivelyVisible &&
                keyboardFocus.IsEffectivelyEnabled && keyboardFocus.IsAttachedToVisualTree() &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), keyboardFocus) &&
                ReferenceEquals(TopLevel.GetTopLevel(keyboardFocus), window) &&
                (ReferenceEquals(keyboardFocus, InspectorXlsxGrid) || InspectorXlsxGrid.IsVisualAncestorOf(keyboardFocus)));

        if (!Current()) return;
        args.Handled = true;
        await WindowClipboardWrites.For(window).TryCopyTextAsync(value, async literal =>
        {
            if (!Current()) throw new OperationCanceledException();
            await clipboard.SetTextAsync(literal);
        });
    }

    private async Task CopyInspectorXlsxRangeAsync(Button button, RoutedEventArgs args, InputElement? keyboardFocus,
        bool wholeSheet = false)
    {
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
            !ReferenceEquals(button, wholeSheet ? InspectorOdsCopyWholeSheet : InspectorXlsxCopyRange) ||
            _workspace is not { } workspace || workspace.ActiveInspectorFile is not { } file ||
            (wholeSheet ? InspectorXlsxGrid.CaptureWholeSheetCopy() : InspectorXlsxGrid.CaptureRangeCopy()) is not { } copy ||
            (wholeSheet ? workspace.CaptureInspectorOdsWholeSheetOwner(copy.Sheet) :
                workspace.CaptureInspectorXlsxRangeOwner(copy.Sheet)) is not { } owner ||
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
            ReferenceEquals(wholeSheet ? workspace.CaptureInspectorOdsWholeSheetOwner(copy.Sheet) :
                workspace.CaptureInspectorXlsxRangeOwner(copy.Sheet), owner) &&
            (!wholeSheet || ReferenceEquals(InspectorXlsxGrid.WholeSheetOwner, owner)) &&
            this.IsAttachedToVisualTree() && IsEffectivelyVisible && window.IsVisible && window.IsActive &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(button), window) &&
            ReferenceEquals(TopLevel.GetTopLevel(InspectorXlsxGrid), window) &&
            ReferenceEquals(button.DataContext, workspace) && ReferenceEquals(InspectorXlsxGrid.DataContext, workspace) &&
            button.IsAttachedToVisualTree() && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            this.IsVisualAncestorOf(button) && this.IsVisualAncestorOf(InspectorXlsxGrid) &&
            InspectorXlsxGrid.IsAttachedToVisualTree() &&
            (wholeSheet ? InspectorXlsxGrid.OwnsWholeSheetCopy(copy) : InspectorXlsxGrid.OwnsRangeCopy(copy)) &&
            ReferenceEquals(window.Clipboard, clipboard) &&
            (keyboardFocus is null || keyboardFocus.IsFocused && keyboardFocus.IsEffectivelyVisible &&
                keyboardFocus.IsEffectivelyEnabled && keyboardFocus.IsAttachedToVisualTree() &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), keyboardFocus) &&
                ReferenceEquals(TopLevel.GetTopLevel(keyboardFocus), window) &&
                (ReferenceEquals(keyboardFocus, InspectorXlsxGrid) || InspectorXlsxGrid.IsVisualAncestorOf(keyboardFocus)));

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
