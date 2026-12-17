using Avalonia.Media;
using Avalonia.Styling;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private const string ImportedCanvasKey = "CanvasBackgroundBrush";
    private SolidColorBrush? _ownedImportedCanvas;
    private ThemeVariant? _beforeImportedCanvasVariant;
    private ThemeVariant? _ownedImportedCanvasVariant;
    private bool _hadLocalCanvasVariant;
    private object? _beforeImportedCanvasResource;
    private bool _hadDirectCanvasResource;

    private void ApplyImportedCanvas(SettingsViewModel? settings)
    {
        if (settings?.ActiveImportedEditorTheme is not { } theme)
        {
            if (_ownedImportedCanvas is null) return;
            if (Resources.TryGetValue(ImportedCanvasKey, out var current) && ReferenceEquals(current, _ownedImportedCanvas))
            {
                Resources.Remove(ImportedCanvasKey);
                if (_hadDirectCanvasResource) Resources[ImportedCanvasKey] = _beforeImportedCanvasResource;
            }
            if (RequestedThemeVariant == _ownedImportedCanvasVariant)
            {
                if (_hadLocalCanvasVariant) RequestedThemeVariant = _beforeImportedCanvasVariant;
                else ClearValue(RequestedThemeVariantProperty);
            }
            _ownedImportedCanvas = null;
            _beforeImportedCanvasResource = null;
            _beforeImportedCanvasVariant = null;
            _ownedImportedCanvasVariant = null;
            _hadLocalCanvasVariant = false;
            _hadDirectCanvasResource = false;
            return;
        }

        if (_ownedImportedCanvas is null)
        {
            _hadLocalCanvasVariant = IsSet(RequestedThemeVariantProperty);
            _beforeImportedCanvasVariant = RequestedThemeVariant;
            _hadDirectCanvasResource = Resources.TryGetValue(ImportedCanvasKey, out _beforeImportedCanvasResource);
        }
        var rgb = theme.CanvasRgb;
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        _ownedImportedCanvas = brush;
        _ownedImportedCanvasVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        RequestedThemeVariant = _ownedImportedCanvasVariant;
        Resources[ImportedCanvasKey] = brush;
    }
}
