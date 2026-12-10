using System.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void LinuxRevealSelection()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || !File.Exists("/bin/mv")) return;
        var root = Directory.CreateTempSubdirectory("libercode-linux-reveal-");
        var bin = root.CreateSubdirectory("fixture-bin").FullName;
        var target = Path.Combine(root.FullName, """a 'quoted' "clip" #100% ? é\name.mp4""");
        var dbusLog = Path.Combine(root.FullName, "dbus-arguments");
        var fallback = Path.Combine(root.FullName, "fallback-arguments");
        File.WriteAllText(target, "disposable file");
        Executable("gdbus", """
            #!/bin/sh
            printf '%s\n' "$@" > "$LC_FIXTURE_DBUS.tmp"
            /bin/mv "$LC_FIXTURE_DBUS.tmp" "$LC_FIXTURE_DBUS"
            exit "$LC_FIXTURE_FAIL"
            """);
        Executable("xdg-open", """
            #!/bin/sh
            printf '%s\n' "$@" > "$LC_FIXTURE_FOLDER.tmp"
            /bin/mv "$LC_FIXTURE_FOLDER.tmp" "$LC_FIXTURE_FOLDER"
            """);
        var env = new Dictionary<string, string>
        {
            ["PATH"] = bin, ["LC_FIXTURE_DBUS"] = dbusLog, ["LC_FIXTURE_FOLDER"] = fallback, ["LC_FIXTURE_FAIL"] = "0"
        };
        var previous = env.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        try
        {
            foreach (var (key, value) in env) Environment.SetEnvironmentVariable(key, value);
            workspace.RevealPathInSystemFileManager(target);
            Await(() => File.Exists(dbusLog) || File.Exists(fallback));
            Require(File.Exists(dbusLog) && !File.Exists(fallback),
                "Linux Reveal selects the exact file over the desktop bus before falling back");
            var args = File.ReadAllLines(dbusLog);
            Require(args.Length == 10 && args.Take(8).SequenceEqual(new[]
            {
                "call", "--session", "--dest", "org.freedesktop.FileManager1", "--object-path", "/org/freedesktop/FileManager1",
                "--method", "org.freedesktop.FileManager1.ShowItems"
            }) && args[9].Length == 0, "Reveal uses the file manager's single-item desktop service call");
            var encoded = args[8];
            Require(encoded.StartsWith("[\"file://", StringComparison.Ordinal) && encoded.EndsWith("\"]", StringComparison.Ordinal) &&
                Uri.UnescapeDataString(encoded[9..^2]) == target &&
                new[] { "%23", "%25", "%3F", "%22", "%5C", "%C3%A9" }.All(escaped => encoded.Contains(escaped, StringComparison.Ordinal)),
                "The file URI escapes special characters without changing the target's path separators");
            Pump(200);
            Require(!File.Exists(fallback), "a successful selection does not also open the directory");

            File.Delete(dbusLog);
            Environment.SetEnvironmentVariable("LC_FIXTURE_FAIL", "1");
            workspace.RevealPathInSystemFileManager(target);
            Await(() => File.Exists(fallback));
            Require(File.Exists(dbusLog) && File.Exists(fallback) && File.ReadAllLines(fallback).SequenceEqual(new[] { root.FullName }),
                "a failed selection falls back to opening only the parent directory");
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> check)
        {
            var timeout = Stopwatch.StartNew();
            while (!check() && timeout.Elapsed < TimeSpan.FromSeconds(4)) Pump(10);
        }

        void Executable(string name, string text)
        {
            var path = Path.Combine(bin, name);
            File.WriteAllText(path, text + "\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
