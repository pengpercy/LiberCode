using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.Helpers;

namespace LiberCode.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        MainWindow.ApplyDesktopChrome(this);
        LeftCaptionSpace.Width = DesktopWindowChrome.LeftCaptionInset;
        LeftCaptionSpace.IsVisible = DesktopWindowChrome.ButtonsOnLeft;
        SmallAppIcon.IsVisible = RightCaptionSpace.IsVisible = !DesktopWindowChrome.ButtonsOnLeft;
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) => MainWindow.MoveTitleBar(this, args);

    private void FocusProviderCatalog(object? sender, RoutedEventArgs args) => ProviderCatalogHeading.BringIntoView();

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == modifier && args.Key == Key.F)
        {
            SettingsSearch.Focus();
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && !args.Handled)
        {
            Close();
            args.Handled = true;
        }
    }
}
