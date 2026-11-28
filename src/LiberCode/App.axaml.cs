using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode;

public partial class App : Application
{
    public Win32PlatformOptions? WindowsOptions { get; set; }
    private SqliteOrchestrationEngine? _engine;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        DesktopWindowChrome.AttachLinuxWindowChrome();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dbPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".libercode",
                "libercode.db");
            _engine = new SqliteOrchestrationEngine(dbPath);
            var vm = new MainWindowViewModel(_engine);
            DataContext = vm;
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => _engine?.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
