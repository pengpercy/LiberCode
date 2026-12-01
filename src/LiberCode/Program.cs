using Avalonia;
using Avalonia.Media;
using LiberCode.Core.Mcp;
using LiberCode.Helpers;

namespace LiberCode;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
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

        using var singleInstance = SingleInstanceGuard.Acquire();
        if (!singleInstance.IsPrimaryInstance)
            return;

        var preview = args.Contains("--preview", StringComparer.OrdinalIgnoreCase);
        BuildAvaloniaApp(preview).StartWithClassicDesktopLifetime(args);
    }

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
