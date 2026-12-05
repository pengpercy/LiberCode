using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using LiberCode.Core.Mcp;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode;

sealed partial class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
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
        if (OperatingSystem.IsMacOS() && Environment.ProcessPath is { } host)
        {
            // When hosted by dotnet, argv[0] is the managed entry path, not the host.
            // Resolve it now so the launcher can run from a different workspace.
            var managedEntry = Path.GetFileName(host) == "dotnet"
                ? Path.GetFullPath(Environment.GetCommandLineArgs()[0])
                : null;
            CodexProcessSession.ConfigureDesktop(host, managedEntry,
                (code, value) => AppDiagnostics.Event(code, value: value));
        }
        try
        {
            using var hangupRegistration = RegisterDesktopHangupHandler();
            AppDiagnostics.Phase("single-instance");
            using var singleInstance = SingleInstanceGuard.Acquire();
            if (!singleInstance.IsPrimaryInstance)
            {
                AppDiagnostics.Event("process.secondary-instance");
                return;
            }

            AppDiagnostics.RecordPreviousDesktopRun();
            var preview = args.Contains("--preview", StringComparer.OrdinalIgnoreCase);
            AppDiagnostics.Phase("avalonia-runtime");
            var exitCode = BuildAvaloniaApp(preview).StartWithClassicDesktopLifetime(args);
            Environment.ExitCode = exitCode;
            AppDiagnostics.Event("desktop.returned", value: exitCode);
        }
        catch (Exception exception)
        {
            AppDiagnostics.Event("desktop.fatal", exception);
            throw;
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

    private static AppBuilder BuildAvaloniaApp(bool preview)
    {
        var windowsOptions = OperatingSystem.IsWindows() ? new Win32PlatformOptions() : null;
        var builder = AppBuilder.Configure(() => new App { WindowsOptions = windowsOptions, IsPreview = preview })
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .With(new MacOSPlatformOptions
            {
                DisableDefaultApplicationMenuItems = false,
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
            builder.With(new X11PlatformOptions { EnableDrawnDecorations = true });
#pragma warning restore AVALONIA_X11_CSD
        }

        return builder;
    }
}
