using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer : UserControl
{
    public Composer() => InitializeComponent();

    private void OpenModelPopup(object? sender, EventArgs args) => ModelPicker.FocusSearch();

    private async void AttachFile(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "添加附件", AllowMultiple = true });
        foreach (var file in files)
        {
            if (!workspace.Attachments.Contains(file.Name))
                workspace.Attachments.Add(file.Name);
        }
    }
}
