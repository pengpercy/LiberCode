using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed record BulkInspectorMenu(ContextMenu Menu, MainWindowViewModel Workspace, MenuItem RightItem,
        MenuItem OtherItem, MainWindowViewModel.InspectorBulkCloseOffer? Right,
        MainWindowViewModel.InspectorBulkCloseOffer? Others);

    private BulkInspectorMenu? _bulkInspectorMenu;

    private void InspectorBulkMenuOpened(object? sender, RoutedEventArgs e)
    {
        _bulkInspectorMenu = null;
        if (sender is not ContextMenu menu || !ReferenceEquals(e.Source, menu)) return;
        var items = menu.Items.OfType<MenuItem>().ToArray();
        var right = items.FirstOrDefault(item => item.Name == "CloseInspectorTabsToRight");
        var others = items.FirstOrDefault(item => item.Name == "CloseOtherInspectorTabs");
        if (right is null || others is null) return;
        right.IsEnabled = others.IsEnabled = false;
        if (_workspace is not { } workspace ||
            (menu.DataContext as InspectorTab ?? right.DataContext as InspectorTab) is not { } anchor) return;
        var rightOffer = workspace.CaptureInspectorBulkClose(anchor, toRight: true);
        var otherOffer = workspace.CaptureInspectorBulkClose(anchor, toRight: false);
        right.IsEnabled = rightOffer is not null;
        others.IsEnabled = otherOffer is not null;
        _bulkInspectorMenu = new(menu, workspace, right, others, rightOffer, otherOffer);
    }

    private void InspectorBulkMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (_bulkInspectorMenu is { } offered && ReferenceEquals(sender, offered.Menu))
            _bulkInspectorMenu = null;
    }

    private void CloseInspectorTabsToRightClick(object? sender, RoutedEventArgs e) =>
        ApplyInspectorBulkMenu(sender, toRight: true);

    private void CloseOtherInspectorTabsClick(object? sender, RoutedEventArgs e) =>
        ApplyInspectorBulkMenu(sender, toRight: false);

    private void ApplyInspectorBulkMenu(object? sender, bool toRight)
    {
        if (_bulkInspectorMenu is not { } menu || !ReferenceEquals(_workspace, menu.Workspace) ||
            !ReferenceEquals(sender, toRight ? menu.RightItem : menu.OtherItem) ||
            (toRight ? menu.Right : menu.Others) is not { } offer) return;
        _bulkInspectorMenu = null;
        menu.Workspace.CloseCapturedInspectorTabs(offer);
    }
}
