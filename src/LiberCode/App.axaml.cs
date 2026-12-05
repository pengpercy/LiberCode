using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using LiberCode.Core.Orchestration;
using Avalonia.Styling;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode;

public partial class App : Application
{
    public Win32PlatformOptions? WindowsOptions { get; set; }

    internal bool IsPreview { get; init; }

    public override void Initialize()
    {
        AppDiagnostics.AttachDispatcher();
        AppDiagnostics.Phase("avalonia-resources");
        AvaloniaXamlLoader.Load(this);
        UiText.SetLanguage("简体中文");
        DesktopWindowChrome.AttachLinuxWindowChrome();
    }

    private void CheckForUpdatesFromMenu(object? sender, EventArgs args)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            window.ShowApplicationUpdateFromMenu();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, args) =>
            {
                AppDiagnostics.Event("desktop.exit.requested", value: args.ApplicationExitCode);
                ComposerAttachment.CleanupDrafts();
            };
            MacAppearance.Attach(this);
            AppDiagnostics.Phase(IsPreview ? "preview-engine" : "database-open");
            var sqlite = IsPreview ? null : new SqliteOrchestrationEngine(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "libercode.db"));

            AppDiagnostics.Phase("workspace-restore");
            var snapshot = IsPreview ? PreviewConversationSnapshot.LoadLocal() : null;
            IOrchestrationEngine engine = sqlite is null ? new InMemoryOrchestrationEngine(snapshot?.Threads) : sqlite;
            var vm = new MainWindowViewModel(engine, IsPreview, snapshot);
            desktop.Exit += (_, _) =>
            {
                vm.StopLocalScheduledTasks();
                vm.CloseOrchestration();
                vm.DisposeUpdater();
                sqlite?.Dispose();
                AppDiagnostics.Event("desktop.cleanup.complete");
            };
            RequestedThemeVariant = vm.Settings.DeviceTheme switch
            {
                "浅色" => ThemeVariant.Light,
                "深色" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
            DataContext = vm;
            AppDiagnostics.Phase("window-create");
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            MacMenuLocalization.Attach(this, window, vm.Settings);
            desktop.MainWindow.Opened += (_, _) =>
            {
                AppDiagnostics.Phase("window-opened");
                vm.StartBackgroundUpdater();
                vm.StartLocalScheduledTasks();
            };
            desktop.MainWindow.Closed += (_, _) => AppDiagnostics.Event("window.closed");
        }

        base.OnFrameworkInitializationCompleted();
    }
}
