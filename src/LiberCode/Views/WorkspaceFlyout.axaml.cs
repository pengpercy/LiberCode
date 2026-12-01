using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceFlyout : UserControl
{
    public WorkspaceFlyout() => InitializeComponent();

    private void DismissOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (DataContext is MainWindowViewModel workspace)
            workspace.CloseOverlayCommand.Execute(null);
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
            return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择项目文件夹" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
            workspace.ProjectLocation = folder;
    }
}
