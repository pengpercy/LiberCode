using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Views;

namespace LiberCode;

public partial class App
{
    private void ConfigureMainWindowZoomMenu()
    {
        var submenu = NativeMenu.GetMenu(this)?.Items.OfType<NativeMenuItem>()
            .SingleOrDefault(item => item.Header == "界面缩放")?.Menu;
        if (submenu is null) return;
        foreach (var item in submenu.Items.OfType<NativeMenuItem>())
        {
            MainWindowZoomAction? change = item.Header switch
            {
                "放大界面" => MainWindowZoomAction.In,
                "缩小界面" => MainWindowZoomAction.Out,
                "实际大小" => MainWindowZoomAction.Reset,
                _ => null
            };
            if (change is { } action) item.Command = new RelayCommand(() => ApplyMainWindowZoom(action));
        }
    }

    // The application menu belongs to the main workspace, not to the
    // independently focused settings/image/dialog window.
    internal void ApplyMainWindowZoom(MainWindowZoomAction change)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            window.TryApplyWorkspaceZoom(change);
    }
}
