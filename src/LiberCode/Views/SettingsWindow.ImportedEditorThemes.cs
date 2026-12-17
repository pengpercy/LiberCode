using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace LiberCode.Views;

public partial class SettingsWindow
{
    // Headless acceptance replaces only the chooser; the modal still opens
    // and reads the returned real local IStorageFile through its normal path.
    internal Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>>? ImportedThemeFileChooser { get; set; }

    private async void OpenImportedEditorTheme(object? sender, RoutedEventArgs args)
    {
        if (!IsVisible || _settings is not { CanImportEditorThemes: true } owner) return;
        if (OwnedWindows.OfType<ImportedThemeImportWindow>().Any(window => window.IsVisible)) return;
        var dialog = new ImportedThemeImportWindow(owner,
            () => IsVisible && ReferenceEquals(_settings, owner) && ReferenceEquals(DataContext, owner),
            ImportedThemeFileChooser);
        await dialog.ShowDialog(this);
    }
}
