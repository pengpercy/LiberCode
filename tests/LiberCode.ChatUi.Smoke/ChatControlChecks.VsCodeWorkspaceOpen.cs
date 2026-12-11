using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Views;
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

        ZedWorkspaceOpen();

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

    private static void ZedWorkspaceOpen()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-zed-open-");
        var project = root.CreateSubdirectory("workspace with spaces").FullName;
        var system = root.CreateSubdirectory("earlier-bin").FullName;
        var later = root.CreateSubdirectory("later-bin").FullName;
        var home = root.CreateSubdirectory("home").FullName;
        var probe = Path.Combine(root.FullName, "version-probed");
        var launch = Path.Combine(root.FullName, "launch");
        var env = new Dictionary<string, string>
        {
            ["PATH"] = system + ":" + later, ["HOME"] = home,
            ["LC_ZED_TEST_PROBE"] = probe, ["LC_ZED_TEST_LAUNCH"] = launch
        };
        var previous = env.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var details = new ThreadDetails { DataContext = workspace };
        var window = new Window { Width = 680, Height = 640, Content = details };
        try
        {
            foreach (var (name, value) in env) Environment.SetEnvironmentVariable(name, value);
            MakeExecutable(system, """
                #!/bin/sh
                if [ "$1" = "--version" ]; then
                    printf '%s\n' 'OpenZFS zed: invalid option' >&2
                    : > "$LC_ZED_TEST_PROBE"
                    exit 1
                fi
                printf '%s\n' 'wrong executable' > "$LC_ZED_TEST_LAUNCH"
                """);
            window.Show();
            Pump(100);
            var dropdown = details.FindControl<Button>("EditorDropdownButton")!;
            var flyout = (Flyout)dropdown.Flyout!;
            var option = ((StackPanel)flyout.Content!).Children.OfType<Button>()
                .SingleOrDefault(button => Equals(button.Content, "Zed")) ??
                throw new InvalidOperationException("The native editor chooser can discover the real Zed rather than offering the OpenZFS daemon.");
            flyout.ShowAt(dropdown);
            WaitFor(() => File.Exists(probe), "editor opening really probes the first executable");
            Require(!option.IsVisible && !File.Exists(launch), "a name collision is not offered or launched as an editor");

            var homeBin = Directory.CreateDirectory(Path.Combine(home, ".local", "bin")).FullName;
            MakeEditor(homeBin, "home");
            flyout.Hide();
            Pump(100);
            flyout.ShowAt(dropdown);
            WaitFor(() => option.IsVisible, "the standalone Zed in the user bin appears in the actual dropdown");
            option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(workspace.DetailsEditor == "Zed", "selecting the visible row changes the native editor preference");
            workspace.OpenPathInConfiguredEditor(project);
            RequireLaunch("home");
            File.Delete(launch);

            File.Delete(Path.Combine(homeBin, "zed"));
            MakeEditor(later, "later");
            flyout.ShowAt(dropdown);
            WaitFor(() => option.IsVisible, "a valid later PATH editor is not hidden by the earlier daemon");
            workspace.OpenPathInConfiguredEditor(project);
            RequireLaunch("later");
        }
        finally
        {
            window.Close();
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
            root.Delete(recursive: true);
        }

        void RequireLaunch(string tag)
        {
            WaitFor(() => File.Exists(launch), "the selected editor starts with a literal project path");
            Require(File.ReadAllLines(launch).SequenceEqual(new[] { tag, project }),
                "only the identified Zed receives the exact workspace argument");
        }

        void MakeEditor(string dir, string tag) => MakeExecutable(dir, $$"""
            #!/bin/sh
            if [ "$1" = "--version" ]; then printf '%s\n' 'Zed 0.200.0'; exit 0; fi
            { printf '%s\n' '{{tag}}'; printf '%s\n' "$@"; } > "$LC_ZED_TEST_LAUNCH.tmp"
            /bin/mv "$LC_ZED_TEST_LAUNCH.tmp" "$LC_ZED_TEST_LAUNCH"
            """);

        static void MakeExecutable(string dir, string body)
        {
            if (!OperatingSystem.IsLinux()) return;
            var path = Path.Combine(dir, "zed");
            File.WriteAllText(path, body + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        static void WaitFor(Func<bool> predicate, string message)
        {
            for (var i = 0; i < 160 && !predicate(); i++) Pump(20);
            Require(predicate(), message);
        }
    }
}
