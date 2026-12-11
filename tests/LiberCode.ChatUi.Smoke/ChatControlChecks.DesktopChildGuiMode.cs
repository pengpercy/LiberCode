using System.Diagnostics;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DesktopChildGuiMode()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/sh") || !File.Exists("/bin/mv")) return;
        var root = Directory.CreateTempSubdirectory("libercode-gui-child-env-");
        var bin = root.CreateSubdirectory("fixture-bin").FullName;
        var browser = Path.Combine(root.FullName, "browser.txt");
        var editor = Path.Combine(root.FullName, "editor.txt");
        WriteExecutable("xdg-open");
        WriteExecutable("code");
        var scope = new Dictionary<string, string?>
        {
            ["PATH"] = bin, ["DISPLAY"] = ":73", ["ELECTRON_RUN_AS_NODE"] = "1", ["APPIMAGE"] = null, ["APPDIR"] = null,
            ["LC_FIXTURE_BROWSER"] = browser, ["LC_FIXTURE_EDITOR"] = editor
        };
        var previous = scope.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            DetailsEditor = "VS Code"
        };
        try
        {
            foreach (var (key, value) in scope) Environment.SetEnvironmentVariable(key, value);
            workspace.OpenPullRequestExternalCommand.Execute("https://fixture.invalid/1");
            Await(browser);
            Require(File.ReadAllLines(browser).SequenceEqual(new[] { "unset", ":73" }),
                "Linux desktop launch does not leak Electron node mode into the browser");
            workspace.OpenPathInConfiguredEditor(root.FullName);
            Await(editor);
            Require(File.ReadAllLines(editor).SequenceEqual(new[] { "unset", ":73" }),
                "Linux desktop launch does not leak Electron node mode into the selected editor");
            Require(Environment.GetEnvironmentVariable("ELECTRON_RUN_AS_NODE") == "1",
                "only the child environment is altered");
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        static void Await(string path)
        {
            var timeout = Stopwatch.StartNew();
            while (!File.Exists(path) && timeout.Elapsed < TimeSpan.FromSeconds(4)) Pump(10);
            Require(File.Exists(path), "the fixture executable started");
        }

        void WriteExecutable(string name)
        {
            var source = name == "xdg-open" ? "LC_FIXTURE_BROWSER" : "LC_FIXTURE_EDITOR";
            var executable = Path.Combine(bin, name);
            var script = """
                #!/bin/sh
                log="$@SOURCE@"
                printf '%s\n' "${ELECTRON_RUN_AS_NODE-unset}" "$DISPLAY" > "$log.tmp"
                /bin/mv "$log.tmp" "$log"
                """.Replace("@SOURCE@", source, StringComparison.Ordinal);
            File.WriteAllText(executable, script + "\n");
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
