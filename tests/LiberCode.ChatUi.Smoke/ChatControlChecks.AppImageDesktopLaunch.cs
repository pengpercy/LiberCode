using System.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void AppImageDesktopLaunch()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || !File.Exists("/bin/mv")) return;
        var root = Directory.CreateTempSubdirectory("libercode-appimage-launch-");
        var mount = root.CreateSubdirectory("mount");
        var bundled = mount.CreateSubdirectory("usr/bin").FullName;
        var bin = root.CreateSubdirectory("host-bin").FullName;
        var hostLib = root.CreateSubdirectory("host-lib").FullName;
        var wrong = Path.Combine(root.FullName, "bundled-app-was-used");
        var file = Path.Combine(root.FullName, "file with spaces.txt");
        File.WriteAllText(file, "isolated fixture");
        WriteExecutable(Path.Combine(bundled, "xdg-open"), """
            #!/bin/sh
            : > "$LC_FIXTURE_WRONG"
            """);
        WriteExecutable(Path.Combine(bin, "gdbus"), """
            #!/bin/sh
            exit 1
            """);
        WriteExecutable(Path.Combine(bin, "xdg-open"), """
            #!/bin/sh
            printf '%s\n' "$#" "$1" "${APPIMAGE-}:${APPDIR-}:${ARGV0-}:${OWD-}" "$PATH" "$DISPLAY" "$LD_LIBRARY_PATH" > "$LC_FIXTURE_LOG.tmp"
            /bin/mv "$LC_FIXTURE_LOG.tmp" "$LC_FIXTURE_LOG"
            """);
        var scoped = new Dictionary<string, string>
        {
            ["PATH"] = $"{bundled}:{bin}",
            ["APPIMAGE"] = Path.Combine(root.FullName, "fixture.AppImage"),
            ["APPDIR"] = mount.FullName, ["ARGV0"] = "fixture.AppImage", ["OWD"] = root.FullName,
            ["LD_LIBRARY_PATH"] = $"{Path.Combine(mount.FullName, "usr/lib")}:{hostLib}",
            ["DISPLAY"] = ":81", ["LC_FIXTURE_WRONG"] = wrong, ["LC_FIXTURE_LOG"] = ""
        };
        var previous = scoped.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            DetailsEditor = "Finder" // This fixture intentionally exercises the generic association.
        };
        try
        {
            foreach (var (key, value) in scoped) Environment.SetEnvironmentVariable(key, value);
            Check("reveal", root.FullName, () => workspace.RevealPathInSystemFileManager(file));
            Check("editor", file, () => workspace.OpenPathInConfiguredEditor(file));
            const string url = "https://fixture.invalid/pr/1";
            Check("browser", url, () => workspace.OpenPullRequestExternalCommand.Execute(url));
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        void Check(string operation, string expectedArgument, Action launch)
        {
            var output = Path.Combine(root.FullName, operation + ".txt");
            Environment.SetEnvironmentVariable("LC_FIXTURE_LOG", output);
            launch();
            var timeout = Stopwatch.StartNew();
            while (!File.Exists(output) && !File.Exists(wrong) && timeout.Elapsed < TimeSpan.FromSeconds(4)) Pump(10);
            Require(!File.Exists(wrong) && File.Exists(output),
                "Linux desktop launches bypass the AppImage mount and preserve the display environment");
            Require(File.ReadAllLines(output).SequenceEqual(new[] { "1", expectedArgument, ":::", bin, ":81", hostLib }),
                "desktop launcher receives one exact target and only host search paths plus the desktop display");
        }

        static void WriteExecutable(string path, string script)
        {
            File.WriteAllText(path, script + "\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
