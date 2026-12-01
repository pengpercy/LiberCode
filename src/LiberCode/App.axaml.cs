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
        AvaloniaXamlLoader.Load(this);
        UiText.SetLanguage("简体中文");
        DesktopWindowChrome.AttachLinuxWindowChrome();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) => ComposerAttachment.CleanupDrafts();
            MacAppearance.Attach(this);
            var sqlite = IsPreview ? null : new SqliteOrchestrationEngine(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".libercode", "libercode.db"));

            var snapshot = IsPreview ? PreviewConversationSnapshot.LoadLocal() : null;
            IOrchestrationEngine engine = sqlite is null ? new InMemoryOrchestrationEngine(snapshot?.Threads) : sqlite;
            var vm = new MainWindowViewModel(engine, IsPreview, snapshot);
            desktop.Exit += (_, _) =>
            {
                vm.CloseOrchestration();
                sqlite?.Dispose();
            };
            RequestedThemeVariant = vm.Settings.DeviceTheme switch
            {
                "浅色" => ThemeVariant.Light,
                "深色" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
            DataContext = vm;
            desktop.MainWindow = new MainWindow { DataContext = vm };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
