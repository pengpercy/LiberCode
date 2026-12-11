using System.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void VsCodeWorkspaceOpen()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || !File.Exists("/bin/mv")) return;
        var root = Directory.CreateTempSubdirectory("libercode-vscode-open-");
        var project = root.CreateSubdirectory("build:2026 with spaces").FullName;
        var bin = root.CreateSubdirectory("fixture-bin").FullName;
        var log = Path.Combine(root.FullName, "editor-arguments");
        var fallback = Path.Combine(root.FullName, "fallback");
        var oddFile = Path.Combine(project, "literal:12");
        File.WriteAllText(oddFile, "not a source position");
        Executable("code", """
            #!/bin/sh
            printf '%s\n' "$@" > "$LC_FIXTURE_CODE.tmp"
            /bin/mv "$LC_FIXTURE_CODE.tmp" "$LC_FIXTURE_CODE"
            """);
        Executable("xdg-open", """
            #!/bin/sh
            : > "$LC_FIXTURE_FALLBACK"
            """);
        var scoped = new Dictionary<string, string>
        {
            ["PATH"] = bin, ["LC_FIXTURE_CODE"] = log, ["LC_FIXTURE_FALLBACK"] = fallback
        };
        var previous = scoped.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            DetailsEditor = "VS Code"
        };
        try
        {
            foreach (var (key, value) in scoped) Environment.SetEnvironmentVariable(key, value);
            workspace.OpenPathInConfiguredEditor(project);
            AwaitLaunch();
            Require(!File.Exists(fallback) && File.Exists(log) &&
                File.ReadAllLines(log).SequenceEqual(new[] { "--new-window", project }),
                "A Linux workspace opens in a distinct VS Code window using its literal directory");
            File.Delete(log);
            workspace.OpenPathInConfiguredEditor(oddFile);
            AwaitLaunch();
            Require(!File.Exists(fallback) && File.Exists(log) && File.ReadAllLines(log).SequenceEqual(new[] { oddFile }),
                "An existing colon-bearing filename remains literal and opens without forcing a new window");
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        void AwaitLaunch()
        {
            var timeout = Stopwatch.StartNew();
            while (!File.Exists(log) && !File.Exists(fallback) && timeout.Elapsed < TimeSpan.FromSeconds(4)) Pump(10);
        }

        void Executable(string name, string text)
        {
            var file = Path.Combine(bin, name);
            File.WriteAllText(file, text + "\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
