using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private async void OpenInspectorPdf(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainWindowViewModel workspace || TopLevel.GetTopLevel(this) is not Window owner) return;
        bool ViewIsCurrent() => IsEffectivelyVisible && owner.IsVisible &&
            ReferenceEquals(DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), owner);

        await workspace.OpenInspectorPdfAsync(ViewIsCurrent, async (path, isCurrent, token) =>
        {
            if (!isCurrent() || await owner.StorageProvider.TryGetFileFromPathAsync(new Uri(path)) is not { } file)
                return false;
            using (file)
            {
                token.ThrowIfCancellationRequested();
                return isCurrent() && file.Path.IsFile && ProjectWorkspace.PathComparer.Equals(file.Path.LocalPath, path) &&
                    await owner.Launcher.LaunchFileAsync(file);
            }
        });
    }
}
