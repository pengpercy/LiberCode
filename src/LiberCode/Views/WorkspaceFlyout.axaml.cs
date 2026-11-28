using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceFlyout : UserControl
{
    public WorkspaceFlyout() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible && DataContext is MainWindowViewModel { IsSearchOpen: true })
            Dispatcher.UIThread.Post(() => SearchField.Focus());
    }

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
