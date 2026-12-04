using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class AppUpdateCard : UserControl
{
    public AppUpdateCard() => InitializeComponent();

    internal FlyoutBase? HostFlyout { get; set; }

    private void Postpone(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { CanPostponeUpdate: true } vm) return;
        HostFlyout?.Hide();
        vm.DismissUpdateIndicatorCommand.Execute(null);
    }
}
