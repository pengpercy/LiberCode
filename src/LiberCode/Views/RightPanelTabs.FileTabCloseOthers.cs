using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record FileTabCloseOthers(Button Tab, ContextMenu Menu, MenuItem Item,
        InspectorOpenFileTab Projection, InlineFileReference File, MainWindowViewModel Workspace, Window Window,
        Func<bool> Current, Func<Func<bool>, Task> Close)
    {
        internal bool Consumed { get; set; }
    }

    private FileTabCloseOthers? _fileTabCloseOthers;

    private void OpenInspectorFileTabCloseOthersMenu(ContextMenu menu)
    {
        RetireInspectorFileTabCloseOthers();
        var item = menu.Items.OfType<MenuItem>().SingleOrDefault(value => value.Name == "CloseOtherInspectorFileTabs");
        if (item is null) return;
        item.IsVisible = false;
        if (item.Tag is not InlineFileReference file || _workspace is not { } owner ||
            !ReferenceEquals(DataContext, owner)) return;
        var tab = InspectorOpenFileTabs.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
            ReferenceEquals(button.ContextMenu, menu) && ReferenceEquals(button.Tag, file) &&
            ReferenceEquals(OwnedFileTabButton(button), button));
        if (tab is not { DataContext: InspectorOpenFileTab projection } ||
            TopLevel.GetTopLevel(tab) is not Window window ||
            owner.CaptureInspectorFileTabCloseOthers(file) is not { } action) return;
        var opening = new FileTabCloseOthers(tab, menu, item, projection, file, owner, window, action.Current, action.Close);
        if (!OwnsMountedCloseOthers(opening) || !opening.Current()) return;
        _fileTabCloseOthers = opening;
        tab.DataContextChanged += InspectorCloseOthersDataContextChanged;
        tab.DetachedFromVisualTree += InspectorCloseOthersDetached;
        window.Deactivated += InspectorCloseOthersWindowDeactivated;
        item.IsVisible = true;
    }

    private bool OwnsMountedCloseOthers(FileTabCloseOthers opening) =>
        ReferenceEquals(_workspace, opening.Workspace) && ReferenceEquals(DataContext, opening.Workspace) &&
        opening.Window.IsVisible && opening.Window.IsActive &&
        ReferenceEquals(TopLevel.GetTopLevel(this), opening.Window) &&
        ReferenceEquals(TopLevel.GetTopLevel(opening.Tab), opening.Window) &&
        ReferenceEquals(OwnedFileTabButton(opening.Tab), opening.Tab) &&
        ReferenceEquals(opening.Tab.DataContext, opening.Projection) &&
        ReferenceEquals(opening.Tab.Tag, opening.File) && ReferenceEquals(opening.Tab.ContextMenu, opening.Menu) &&
        opening.Menu.Items.Contains(opening.Item) && ReferenceEquals(opening.Item.Tag, opening.File);

    private void InspectorFileTabCloseOthersMenuClosed(object? sender)
    {
        if (_fileTabCloseOthers is { Consumed: false } opening && ReferenceEquals(sender, opening.Menu))
            RetireInspectorFileTabCloseOthers();
    }

    private void InspectorCloseOthersDataContextChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCloseOthers?.Tab)) RetireInspectorFileTabCloseOthers();
    }

    private void InspectorCloseOthersDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCloseOthers?.Tab)) RetireInspectorFileTabCloseOthers();
    }

    private void InspectorCloseOthersWindowDeactivated(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _fileTabCloseOthers?.Window)) RetireInspectorFileTabCloseOthers();
    }

    private void RetireInvalidInspectorFileTabCloseOthers()
    {
        if (_fileTabCloseOthers is { } opening &&
            (!OwnsMountedCloseOthers(opening) || (!opening.Consumed && !opening.Current())))
            RetireInspectorFileTabCloseOthers();
    }

    private void RetireInspectorFileTabCloseOthers()
    {
        if (_fileTabCloseOthers is not { } opening) return;
        _fileTabCloseOthers = null;
        opening.Tab.DataContextChanged -= InspectorCloseOthersDataContextChanged;
        opening.Tab.DetachedFromVisualTree -= InspectorCloseOthersDetached;
        opening.Window.Deactivated -= InspectorCloseOthersWindowDeactivated;
        opening.Item.IsVisible = false;
    }

    private async void CloseOtherInspectorFileTabsClick(object? sender, RoutedEventArgs args)
    {
        if (_fileTabCloseOthers is not { Consumed: false } opening || !opening.Menu.IsOpen ||
            !ReferenceEquals(sender, opening.Item) || !opening.Item.IsEffectivelyEnabled ||
            !opening.Item.IsEffectivelyVisible || !OwnsMountedCloseOthers(opening) || !opening.Current()) return;
        opening.Consumed = true;
        try
        {
            await opening.Close(() => ReferenceEquals(_fileTabCloseOthers, opening) && OwnsMountedCloseOthers(opening));
        }
        finally
        {
            if (ReferenceEquals(_fileTabCloseOthers, opening)) RetireInspectorFileTabCloseOthers();
        }
    }
}
