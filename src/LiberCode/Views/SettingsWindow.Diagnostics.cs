using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class SettingsWindow
{
    private async void CopyDiagnosticLogDirectory(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SettingRowViewModel { LocalDiagnosticLogDirectory: { } path } } ||
            Clipboard is not { } clipboard)
            return;

        try { await clipboard.SetTextAsync(path); }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or
            System.Runtime.InteropServices.ExternalException)
        {
            // The exact path is still visible and selectable if clipboard access is unavailable.
        }
    }
}
