using Avalonia;
using Avalonia.Media;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.Providers;

namespace LiberCode;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--mcp-bridge", StringComparer.OrdinalIgnoreCase))
        {
            var dbPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".libercode",
                "libercode.db");
            using var engine = new SqliteOrchestrationEngine(dbPath);
            var delegations = new DelegationCoordinator(engine);
            var mcp = new OrchestratorMcpServer(engine, delegations, BuiltInProviderCatalog.GetDefaultInstances);
            mcp.ServeStdioAsync(Console.In, Console.Out).GetAwaiter().GetResult();
            return;
        }

        using var singleInstance = SingleInstanceGuard.Acquire();
        if (!singleInstance.IsPrimaryInstance)
            return;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var windowsOptions = OperatingSystem.IsWindows() ? new Win32PlatformOptions() : null;
        var builder = AppBuilder.Configure(() => new App { WindowsOptions = windowsOptions })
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
