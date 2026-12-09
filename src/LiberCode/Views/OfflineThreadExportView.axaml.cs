using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class OfflineThreadExportView : UserControl
{
    // Instance-scoped picker seam used by headless desktop acceptance. Live use always opens the OS picker.
    internal Func<Task<string?>>? SavePathSelector { get; set; }
    public OfflineThreadExportView() => InitializeComponent();

    private async void SaveOfflineCopy(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not DevicePairingSettings settings || TopLevel.GetTopLevel(this) is not Window window) return;
        await settings.SaveOfflineExcerptAsync(SavePathSelector ?? (() => ChooseLocalPathAsync(window)),
            () => window.IsVisible && IsEffectivelyVisible && ReferenceEquals(DataContext, settings));
    }

    private static async Task<string?> ChooseLocalPathAsync(Window window)
    {
        if (!window.StorageProvider.CanSave) throw new NotSupportedException();
        using var selected = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.T("保存离线 HTML"),
            SuggestedFileName = "libercode-offline.html",
            DefaultExtension = "html",
            FileTypeChoices = [new FilePickerFileType("HTML") { Patterns = ["*.html"] }]
        });
        return selected is null ? null : selected.TryGetLocalPath() ?? throw new IOException("Only a local file is supported.");
    }
}
