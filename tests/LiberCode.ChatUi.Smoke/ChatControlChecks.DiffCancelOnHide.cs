using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DiffCancelOnHide()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-hide-process-");
        var repo = Directory.CreateDirectory(Path.Combine(fixture.FullName, "source"));
        var bin = Directory.CreateDirectory(Path.Combine(fixture.FullName, "bin"));
        var entered = Path.Combine(fixture.FullName, "entered");
        var gate = Path.Combine(fixture.FullName, "gate");
        const string enteredEnv = "LIBERCODE_FIXTURE_DIFF_HIDE_ENTERED";
        const string gateEnv = "LIBERCODE_FIXTURE_DIFF_HIDE_GATE";
        var path = Environment.GetEnvironmentVariable("PATH");
        var oldEntered = Environment.GetEnvironmentVariable(enteredEnv);
        var oldGate = Environment.GetEnvironmentVariable(gateEnv);
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "local");
            var changed = Path.Combine(repo.FullName, "changed.txt");
            File.WriteAllText(changed, "initial baseline\n");
            Git("add", "--", "changed.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                "commit.gpgsign=false", "commit", "-qm", "fixture");
            File.WriteAllText(changed, "first local change\n");

            var shim = Path.Combine(bin.FullName, "git");
            File.WriteAllText(shim, """
                #!/bin/sh
                for argument do
                    if [ "$argument" = "diff" ] && [ -f "$LIBERCODE_FIXTURE_DIFF_HIDE_GATE" ]; then
                        printf '%s\n' "$$" > "$LIBERCODE_FIXTURE_DIFF_HIDE_ENTERED"
                        while [ -f "$LIBERCODE_FIXTURE_DIFF_HIDE_GATE" ]; do /bin/sleep 0.02; done
                        break
                    fi
                done
                export GIT_ALLOW_PROTOCOL=file GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
                exec /usr/bin/git "$@"
                """ + Environment.NewLine);
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", bin.FullName + Path.PathSeparator + path);
            Environment.SetEnvironmentVariable(enteredEnv, entered);
            Environment.SetEnvironmentVariable(gateEnv, gate);
            workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(workspace, repo.FullName) is null, "the disposable Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 700, Height = 560, Content = panel };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !workspace.IsDiffLoading && Shows("first local change"), "initial real working-tree content is displayed");

            File.WriteAllText(gate, "hold");
            workspace.RefreshDiffFilesCommand.Execute(null);
            int pid = 0;
            Wait(() => File.Exists(entered) && int.TryParse(File.ReadAllText(entered), out pid) && workspace.IsDiffLoading,
                "the visible panel has a real Git diff process in progress");
            workspace.ToggleRightPanelCommand.Execute(null);
            Require(!workspace.IsRightPanelOpen && !workspace.IsDiffLoading, "closing Changes clears its loading status");
            Wait(() => !Alive(pid), "Hiding the native Changes panel cancels its active Git diff.", 2500);
            File.Delete(gate);
            File.WriteAllText(changed, "latest local change\n");
            Require(!Shows("latest local change"), "the old view remains unchanged while hidden");
            workspace.ToggleRightPanelCommand.Execute(null);
            Wait(() => workspace.IsRightPanelOpen && !workspace.IsDiffLoading && Shows("latest local change"),
                "reopening starts a fresh real diff and publishes the changed bytes");
        }
        finally
        {
            File.Delete(gate);
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            foreach (var (key, value) in new[] { ("PATH", path), (enteredEnv, oldEntered), (gateEnv, oldGate) })
                Environment.SetEnvironmentVariable(key, value);
            fixture.Delete(recursive: true);
        }

        bool Shows(string text) => workspace!.InspectorDiffFiles.Any(row => row.Lines.Any(line => line.Source == text));

        void Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "/usr/bin/git", args, timeout.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                    ["GIT_CONFIG_NOSYSTEM"] = "1" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "the file-only Git fixture was prepared");
        }

        static bool Alive(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }

        static void Wait(Func<bool> condition, string description, int milliseconds = 8000)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition() && stopwatch.ElapsedMilliseconds < milliseconds) Pump(10);
            Require(condition(), description);
        }
    }
}
