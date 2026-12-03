using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ProjectSettingsView : UserControl
{
    public ProjectSettingsView() => InitializeComponent();

    private async void BrowseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel { SelectedProject: { } project } settings ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return;
        try
        {
            using var start = Path.IsPathFullyQualified(project.Location) && Directory.Exists(project.Location)
                ? await storage.TryGetFolderFromPathAsync(project.Location) : null;
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.T("添加文件夹"), AllowMultiple = false, SuggestedStartLocation = start
            });
            using var folder = folders.FirstOrDefault();
            if (settings.SelectedProject == project && folder?.TryGetLocalPath() is { } path)
            {
                settings.ProjectFolderInput = path;
                settings.AddProjectFolderCommand.Execute(null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            if (settings.SelectedProject == project) settings.ProjectSettingsFeedback = ex.Message;
        }
    }
}
