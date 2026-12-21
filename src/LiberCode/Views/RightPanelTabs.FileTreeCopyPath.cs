using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record FileTreeCopyPath(Button Row, ContextMenu Menu, FileTreeNode Node,
        MainWindowViewModel Workspace, Window Window, long Visit, string Checkout, string Query);
    private FileTreeCopyPath? _fileTreeCopyPathMenu;
    private FileTreeCopyPath? _fileTreeCopyPathFeedbackOwner;

    private void WireFileTreeCopyPathRow(Button row)
    {
        if (row.ContextMenu is not { } menu) return;
        menu.Opened += (_, _) =>
        {
            RetireFileTreeCopyPath();
            if (row.DataContext is not FileTreeNode node || _workspace is not { } owner ||
                TopLevel.GetTopLevel(row) is not Window window) return;
            var opening = new FileTreeCopyPath(row, menu, node, owner, window,
                owner.ComposerDraftVisit, owner.InspectorViewportCheckout, owner.FileTreeSearchQuery);
            if (OwnsFileTreeCopyPath(opening)) _fileTreeCopyPathMenu = opening;
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_fileTreeCopyPathMenu?.Menu, menu)) _fileTreeCopyPathMenu = null;
        };
        row.DataContextChanged += (_, _) => RetireFileTreeCopyPathRow(row);
        row.DetachedFromVisualTree += (_, _) => RetireFileTreeCopyPathRow(row);
    }

    private bool OwnsFileTreeCopyPath(FileTreeCopyPath opening) =>
        ReferenceEquals(DataContext, opening.Workspace) && ReferenceEquals(_workspace, opening.Workspace) &&
        opening.Workspace.ComposerDraftVisit == opening.Visit &&
        opening.Workspace.InspectorViewportCheckout == opening.Checkout &&
        opening.Workspace.FileTreeSearchQuery == opening.Query &&
        opening.Workspace is { CanShowLocalFileTreePathHint: true,
            IsRightPanelOpen: true, IsFilesTab: true, IsFileTreeVisible: true, IsFileContentSearchMode: false,
            IsOverlayOpen: false, IsSettingsOpen: false, IsModelPickerOpen: false } &&
        opening.Row.IsEffectivelyVisible && opening.Row.IsEffectivelyEnabled &&
        InspectorFileTreeRows.IsVisualAncestorOf(opening.Row) &&
        ReferenceEquals(opening.Row.DataContext, opening.Node) && ReferenceEquals(opening.Row.ContextMenu, opening.Menu) &&
        opening.Window.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(opening.Row), opening.Window) &&
        opening.Workspace.VisibleFileTreeNodes.Any(node => ReferenceEquals(node, opening.Node));

    private void RetireFileTreeCopyPathRow(Button row)
    {
        if (ReferenceEquals(_fileTreeCopyPathMenu?.Row, row) ||
            ReferenceEquals(_fileTreeCopyPathFeedbackOwner?.Row, row))
            RetireFileTreeCopyPath();
    }

    private void RetireInvalidFileTreeCopyPath()
    {
        if ((_fileTreeCopyPathMenu ?? _fileTreeCopyPathFeedbackOwner) is { } active && !OwnsFileTreeCopyPath(active))
            RetireFileTreeCopyPath();
    }

    private void RetireFileTreeCopyPath()
    {
        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = null;
        FileTreeCopyPathFeedback.IsVisible = false;
    }

    private async void FileTreeCopyFullPathClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTreeCopyPathMenu is not { } opening || !opening.Menu.IsOpen ||
            sender is not MenuItem { Name: "CopyFileTreeFullPath", IsEffectivelyVisible: true, IsEffectivelyEnabled: true } item ||
            !opening.Menu.Items.Contains(item) || !ReferenceEquals(item.Tag, opening.Node) ||
            !OwnsFileTreeCopyPath(opening)) return;

        _fileTreeCopyPathMenu = null;
        _fileTreeCopyPathFeedbackOwner = opening;
        bool Current() => ReferenceEquals(_fileTreeCopyPathFeedbackOwner, opening) && OwnsFileTreeCopyPath(opening);
        var attempted = false;
        var denied = false;
        // This action copies only the pathname already shown by the tree. The
        // observer handles platform exceptions without exposing their contents.
        var completed = await WindowClipboardWrites.For(opening.Window).TryCopyTextAsync(opening.Node.FullPath, async text =>
        {
            if (!Current()) return;
            attempted = true;
            if (InspectorClipboardWriter is { } write) denied = !await write(text);
            else if (opening.Window.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
            else denied = true;
        });
        if (Current() && attempted && (!completed || denied))
            FileTreeCopyPathFeedback.IsVisible = true;
    }
}
