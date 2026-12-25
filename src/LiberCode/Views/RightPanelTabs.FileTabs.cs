using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void PreviewInspectorTreeFileClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: FileTreeNode node } && DataContext is MainWindowViewModel workspace)
            _ = workspace.PreviewInspectorTreeFileAsync(node);
    }

    private void SelectInspectorFileTabClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: InlineFileReference file } && DataContext is MainWindowViewModel workspace)
            _ = workspace.SelectInspectorFileTabAsync(file);
    }

    private void InspectorFileTabMenuOpened(object? sender, RoutedEventArgs args)
    {
        if (sender is ContextMenu menu)
        {
            OpenInspectorFileTabCopyPathMenu(menu);
            OpenInspectorFileTabCloseOthersMenu(menu);
            foreach (var item in menu.Items.OfType<MenuItem>())
                if (item.Name == "KeepInspectorFileOpen")
                    item.IsVisible = item.Tag is InlineFileReference file &&
                        DataContext is MainWindowViewModel workspace && workspace.CanKeepInspectorFileTab(file);
        }
    }

    private void InspectorFileTabMenuClosed(object? sender, RoutedEventArgs args)
    {
        InspectorFileTabCopyPathMenuClosed(sender, args);
        InspectorFileTabCloseOthersMenuClosed(sender);
    }

    private void KeepInspectorFileTabClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: InlineFileReference file } && DataContext is MainWindowViewModel workspace)
            workspace.KeepInspectorFileTab(file);
    }

    private void CloseInspectorFileTabClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: InlineFileReference file } && DataContext is MainWindowViewModel workspace)
            workspace.CloseFileCommand.Execute(file);
    }
}
