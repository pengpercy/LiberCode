using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using LiberCode.Core.Mcp;
using LiberCode.Core.Projects;
using LiberCode.Core.Updates;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode;

sealed partial class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine(AppVersionProvider.GetCurrentVersion(typeof(Program).Assembly));
            return;
        }

        if (ProjectLifecycleProcess.TryRunMacLauncher(args, out var projectActionExit))
        {
            Environment.ExitCode = projectActionExit;
            return;
        }

        if (args.Contains(ScheduledWorkerBootstrap.Argument, StringComparer.Ordinal))
        {
            // This entry point accepts no path, prompt, credentials or other overrides.
            Environment.ExitCode = args.Length == 1 ? RunScheduledWorker() : 64;
            return;
        }

        if (CodexProcessSession.TryRunLauncher(args, out var launcherExit))
        {
            Environment.ExitCode = launcherExit;
            return;
        }

        var bridge = Array.IndexOf(args, "--mcp-bridge");
        if (bridge >= 0)
        {
            try
            {
                if (bridge + 1 >= args.Length) throw new ArgumentException("An active LiberCode run is required.");
                OrchestratorPipe.ForwardAsync(args[bridge + 1], Console.OpenStandardInput(), Console.OpenStandardOutput()).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ArgumentException)
            {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 1;
            }
            return;
        }

        AppDiagnostics.Start();
        ConfigureMacProviderLauncher();
        try
        {
            using var hangupRegistration = RegisterDesktopHangupHandler();
            AppDiagnostics.Phase("single-instance");
            var startedUtc = DateTime.UtcNow;
            using var singleInstance = SingleInstanceGuard.Acquire();
            var preview = args.Contains("--preview", StringComparer.OrdinalIgnoreCase);
            if (!singleInstance.IsPrimaryInstance)
            {
                AppDiagnostics.Event("process.secondary-instance");
                if (!preview && DesktopInstanceActivation.Request())
                    AppDiagnostics.Event("process.secondary-instance.activation-sent");
                return;
            }

            using var activation = !preview && OperatingSystem.IsLinux() ? new DesktopInstanceActivation(null, startedUtc) : null;
            AppDiagnostics.RecordPreviousDesktopRun();
            if (OperatingSystem.IsMacOS() && args.Contains(MacAppUpdateInstaller.StartupArgument, StringComparer.Ordinal) &&
                !MacAppUpdateInstaller.TryBeginStartup(args, AppVersionProvider.GetCurrentVersion(typeof(Program).Assembly)))
            {
                AppDiagnostics.Event("app.update.startup-unbound");
                Environment.ExitCode = 1;
                return;
            }
            AppDiagnostics.Phase("avalonia-runtime");
            var exitCode = BuildAvaloniaApp(preview, activation: activation).StartWithClassicDesktopLifetime(args);
            Environment.ExitCode = exitCode;
            AppDiagnostics.Event("desktop.returned", value: exitCode);
        }
        catch (Exception exception)
        {
            AppDiagnostics.Event("desktop.fatal", exception);
            throw;
        }
    }

    private static int RunScheduledWorker()
    {
        // Unsupported/manual invocations without a registered opt-in are inert.
        if (!(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())) return 0;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return 0;
        var path = Path.Combine(home, ".libercode", "libercode.db");
        if (!ScheduledWorkerRegistration.IsInstalledForDatabase(path)) return 0;
        using var lease = ScheduledWorkerBootstrap.TryAdmit(path, ScheduledWorkerRegistration.IsOptedIn);
        if (lease is null) return 0;

        using var worker = new ScheduledWorkerBootstrap(path);
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
        {
            signal.Cancel = true;
            worker.RequestStop(143);
        });
        try
        {
            ConfigureMacProviderLauncher();
            // No desktop single-instance guard, previous-run log, or window.
            return BuildAvaloniaApp(false, worker).StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"LiberCode scheduled worker could not start ({error.GetType().Name}).");
            return 1;
        }
    }

    private static void ConfigureMacProviderLauncher()
    {
        if (OperatingSystem.IsMacOS() && Environment.ProcessPath is { } host)
        {
            // When hosted by dotnet, argv[0] is the managed entry path, not the host.
            // Resolve it now so the launcher can run from a different workspace.
            var managedEntry = Path.GetFileName(host) == "dotnet"
                ? Path.GetFullPath(Environment.GetCommandLineArgs()[0])
                : null;
            ProjectLifecycleProcess.ConfigureMacLauncher(host, managedEntry);
            CodexProcessSession.ConfigureDesktop(host, managedEntry,
                (code, value) => AppDiagnostics.Event(code, value: value));
        }
    }

    private static PosixSignalRegistration? RegisterDesktopHangupHandler()
    {
        // A desktop process started by launchd has no terminal lifecycle to follow.
        // Keep the default behavior for terminal launches and the MCP bridge.
        if (!OperatingSystem.IsMacOS() || GetParentProcessId() != 1) return null;

        return PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
        {
            context.Cancel = true;
            AppDiagnostics.Event("desktop.signal.sighup");
        });
    }

    [LibraryImport("libSystem.B.dylib", EntryPoint = "getppid")]
    private static partial int GetParentProcessId();

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(false);

    private static AppBuilder BuildAvaloniaApp(bool preview, ScheduledWorkerBootstrap? worker = null,
        DesktopInstanceActivation? activation = null)
    {
        var windowsOptions = OperatingSystem.IsWindows() ? new Win32PlatformOptions() : null;
        // Resolve the local desktop preference before any editable window
        // is created. Preview and background workers do not probe GTK.
        var gtkPrimaryPasteEnabled = preview || worker is not null || GtkPrimaryPaste.ReadEnabled();
        var builder = AppBuilder.Configure(() => new App
        {
            WindowsOptions = windowsOptions, IsPreview = preview, ScheduledWorker = worker, InstanceActivation = activation,
            GtkPrimaryPasteEnabled = gtkPrimaryPasteEnabled
        });
        // User systemd does not depend on DISPLAY, Wayland, portal or an open LiberCode window.
        if (worker is not null && OperatingSystem.IsLinux())
            return builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
        builder = builder.UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .With(new MacOSPlatformOptions
            {
                ShowInDock = worker is null,
                DisableDefaultApplicationMenuItems = worker is not null,
                DisableNativeMenus = worker is not null,
                DisableSetProcessName = true,
                DisableAvaloniaAppDelegate = false
            });

        if (windowsOptions is not null)
            builder.With(windowsOptions);

        if (OperatingSystem.IsLinux())
        {
            builder.With(new FontManagerOptions
            {
                DefaultFamilyName = "fonts:Inter#Inter"
            });
        }

        if (DesktopWindowChrome.LinuxButtonSide is not null)
        {
#pragma warning disable AVALONIA_X11_CSD
            builder.With(new X11PlatformOptions { EnableDrawnDecorations = true, WmClass = "libercode" });
#pragma warning restore AVALONIA_X11_CSD
        }

        return builder;
    }
}
