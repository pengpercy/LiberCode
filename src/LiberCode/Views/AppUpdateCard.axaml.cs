using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class AppUpdateCard : UserControl
{
    public AppUpdateCard()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPopupKeyDown, RoutingStrategies.Tunnel);
    }

    private FlyoutBase? _hostFlyout;

    internal static void PrepareFlyout(object? sender, MainWindowViewModel? workspace)
    {
        if (sender is not Flyout { Content: AppUpdateCard card } flyout) return;
        // Flyout measures its presenter and creates the popup host after
        // Opening, but before Opened. Bind the actual update state for that
        // first measure and avoid a separately resizing native popup window.
        card.DataContext = workspace;
        card._hostFlyout = flyout;
        flyout.Popup.ShouldUseOverlayLayer = true;
    }

    private void OnPopupKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _hostFlyout is not { IsOpen: true } flyout) return;
        e.Handled = true;
        flyout.Hide();
    }

    private void Postpone(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { CanPostponeUpdate: true } vm) return;
        _hostFlyout?.Hide();
        vm.DismissUpdateIndicatorCommand.Execute(null);
    }
}
