using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Chrome;
using Avalonia.Markup.Xaml;
using LiberCode.Core.Orchestration;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.Core.Updates;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode;

public partial class App : Application
{
    internal const string ProseTypographyResource = "WorkspaceProseFontSize";

    public Win32PlatformOptions? WindowsOptions { get; set; }

    private DesktopWebLinkActivation? _desktopWebLinks;

    internal bool IsPreview { get; init; }
    internal bool GtkPrimaryPasteEnabled { get; init; } = true;
    internal ScheduledWorkerBootstrap? ScheduledWorker { get; init; }
    internal DesktopInstanceActivation? InstanceActivation { get; init; }

    // Startup resolves the same whitelist as a live settings change.
    internal static ThemeVariant ResolveDeviceTheme(string? preference) => preference switch
    {
        "浅色" => ThemeVariant.Light,
        "深色" => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };

    public override void Initialize()
    {
        if (ScheduledWorker is not null) return; // No XAML menu, styling or native window hooks.
        AppDiagnostics.AttachDispatcher();
        AppDiagnostics.Phase("avalonia-resources");
        AvaloniaXamlLoader.Load(this);
        ConfigureMainWindowZoomMenu();
        Resources[ProseTypographyResource] = 14d;
        if (!IsPreview)
        {
            _desktopWebLinks = new DesktopWebLinkActivation();
            _desktopWebLinks.Subscribe(this);
        }
        UiText.SetLanguage("简体中文");
        if (OperatingSystem.IsLinux())
        {
            Styles.Add((Styles)this.FindResource("LinuxWindowChromeStyles")!);
            DesktopWindowChrome.AttachLinuxWindowChrome();
            if (!GtkPrimaryPasteEnabled) GtkPrimaryPaste.AttachDisabledGuard();
        }
        else if (OperatingSystem.IsWindows())
        {
            Control.LoadedEvent.AddClassHandler<Panel>((panel, _) =>
            {
                if (panel.TemplatedParent is not WindowDrawnDecorations) return;
                if (panel.Name == "PART_OverlayPanel")
                {
                    if (panel is StackPanel stack) stack.Spacing = 0;
                    panel.Margin = default;
                }
                else if (panel.Name == "PART_OverlayWrapper")
                {
                    panel.Margin = default;
                }
            });
        }
    }

    private void CheckForUpdatesFromMenu(object? sender, EventArgs args)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            window.ShowApplicationUpdateFromMenu();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ScheduledWorker is { } worker)
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime workerDesktop)
                Dispatcher.UIThread.Post(() => StartScheduledWorker(workerDesktop, worker), DispatcherPriority.Background);
            base.OnFrameworkInitializationCompleted();
            return;
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, args) =>
            {
                AppDiagnostics.Event("desktop.exit.requested", value: args.ApplicationExitCode);
                _desktopWebLinks?.Dispose();
                ComposerAttachment.CleanupDrafts();
            };
            MacAppearance.Attach(this);
            var initializing = true;
            if (IsPreview)
                desktop.MainWindow = CreateDesktopWindow(desktop, null);
            else
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".libercode", "libercode.db");
                var recovery = new DesktopStartupRecovery(OpenWorkspaceWindowAsync, window =>
                {
                    desktop.MainWindow = window;
                    if (!initializing) window.Show();
                }, code => desktop.Shutdown(code));
                desktop.Exit += (_, _) => recovery.Dispose();
                recovery.Start();

                async Task<Window> OpenWorkspaceWindowAsync(CancellationToken token)
                {
                    AppDiagnostics.Phase("database-open");
                    var sqlite = initializing ? OpenStartupWorkspace(path) :
                        await Task.Run(() => OpenStartupWorkspace(path), token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        return CreateDesktopWindow(desktop, sqlite);
                    }
                    catch
                    {
                        sqlite.Dispose();
                        throw;
                    }
                }
            }
            initializing = false;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static SqliteOrchestrationEngine OpenStartupWorkspace(string path)
    {
        try
        {
            return new SqliteOrchestrationEngine(path,
                migration => AppDiagnostics.Event(migration.DiagnosticCode, value: migration.Current));
        }
        catch (InvalidOperationException error) when (HasUnsupportedWorkspaceSchema(path))
        {
            throw new DesktopStartupStorageException(StartupStorageFailure.Incompatible, error);
        }
        catch (Exception error) when (DesktopStartupRecovery.Classify(error) is not null)
        {
            throw new DesktopStartupStorageException(DesktopStartupRecovery.Classify(error)!.Value, error);
        }
    }

    private static bool HasUnsupportedWorkspaceSchema(string path)
    {
        try { return SqliteOrchestrationEngine.ReadSchemaPreflight(path).Status == DatabaseSchemaStatus.Unsupported; }
        catch (Exception error) when (DesktopStartupRecovery.Classify(error) is not null) { return false; }
    }

    private Window CreateDesktopWindow(IClassicDesktopStyleApplicationLifetime desktop, SqliteOrchestrationEngine? sqlite)
    {
        if (IsPreview) AppDiagnostics.Phase("preview-engine");
        AppDiagnostics.Phase("workspace-restore");
        var snapshot = IsPreview ? PreviewConversationSnapshot.LoadLocal() : null;
        IOrchestrationEngine engine = sqlite is null ? new InMemoryOrchestrationEngine(snapshot?.Threads) : sqlite;
        var vm = new MainWindowViewModel(engine, IsPreview, snapshot);
        desktop.Exit += (_, _) =>
        {
            // Keep the foreground scheduler lease through orchestration shutdown.
            try { vm.CloseOrchestration(); }
            finally { vm.StopLocalScheduledTasks(); }
            vm.DisposeUpdater();
            sqlite?.Dispose();
            AppDiagnostics.Event("desktop.cleanup.complete");
        };
        RequestedThemeVariant = ResolveDeviceTheme(vm.Settings.DeviceTheme);
        DataContext = vm;
        AppDiagnostics.Phase("window-create");
        var window = new MainWindow { DataContext = vm };
        DesktopWindowPlacement.Prepare(window, DesktopWindowPlacement.Kind.Main);
        _desktopWebLinks?.Subscribe(this);
        _desktopWebLinks?.Attach(window);
        MacMenuLocalization.Attach(this, window, vm.Settings);
        var windowClosed = false;
        window.Opened += (_, _) =>
        {
            AppDiagnostics.Phase("window-opened");
            InstanceActivation?.Attach(() => Dispatcher.UIThread.Post(() =>
            {
                if (windowClosed || !ReferenceEquals(desktop.MainWindow, window) || !window.IsVisible) return;
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }));
            vm.StartBackgroundUpdater();
            vm.StartLocalScheduledTasks();
            vm.StartLocalAutoSettle();
        };
        if (!IsPreview && OperatingSystem.IsMacOS() && desktop.Args is [MacAppUpdateInstaller.StartupArgument, _, _] startupArgs)
            window.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible && MacAppUpdateInstaller.TryAcknowledgeStartup(startupArgs,
                        AppVersionProvider.GetCurrentVersion(typeof(App).Assembly)))
                    AppDiagnostics.Event("app.update.startup-ready");
            }, DispatcherPriority.Background);
        window.Closed += (_, _) =>
        {
            windowClosed = true;
            vm.StopLocalAutoSettle();
            AppDiagnostics.Event("window.closed");
        };
        return window;
    }

    private static void StartScheduledWorker(IClassicDesktopStyleApplicationLifetime desktop, ScheduledWorkerBootstrap worker)
    {
        if (worker.Stopping.IsCancellationRequested)
        {
            desktop.Shutdown(worker.ExitCode);
            return;
        }
        if (!ScheduledWorkerBootstrap.CanAdmit(worker.DatabasePath, ScheduledWorkerRegistration.IsOptedIn))
        {
            desktop.Shutdown();
            return;
        }

        SqliteOrchestrationEngine? sqlite = null;
        MainWindowViewModel? workspace = null;
        CancellationTokenRegistration stop = default;
        var ownsExit = false;
        try
        {
            sqlite = ScheduledWorkerBootstrap.OpenAdmittedDatabase(worker.DatabasePath, ScheduledWorkerRegistration.IsOptedIn);
            if (sqlite is null)
            {
                desktop.Shutdown();
                return;
            }
            workspace = new MainWindowViewModel(sqlite, false, null, null, null, null, scheduledWorker: true);
            var owner = workspace;
            stop = worker.Stopping.Register(() =>
                Dispatcher.UIThread.Post(owner.CancelScheduledWorkerPass, DispatcherPriority.Send));
            desktop.Exit += (_, _) => Cleanup();
            ownsExit = true;
            if (worker.Stopping.IsCancellationRequested)
            {
                desktop.Shutdown(worker.ExitCode);
                return;
            }
            owner.StartLocalScheduledTasks(backgroundWorker: true, workerCompleted: () =>
                Dispatcher.UIThread.Post(() => desktop.Shutdown(worker.ExitCode), DispatcherPriority.Background),
                workerLeaseAlreadyHeld: true);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"LiberCode scheduled worker startup failed ({error.GetType().Name}).");
            if (!ownsExit) Cleanup();
            desktop.Shutdown(1);
        }

        void Cleanup()
        {
            stop.Dispose();
            try { workspace?.StopLocalScheduledTasks(); }
            finally
            {
                try { workspace?.CloseScheduledWorkerOrchestration(); }
                finally
                {
                    workspace?.DisposeUpdater();
                    sqlite?.Dispose();
                }
            }
        }
    }
}
