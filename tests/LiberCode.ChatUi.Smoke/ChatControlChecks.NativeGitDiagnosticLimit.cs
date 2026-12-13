using System.Diagnostics;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeGitDiagnosticLimit()
    {
        if (!OperatingSystem.IsLinux()) return;
        var temp = Directory.CreateTempSubdirectory("lc-git-diagnostic-");
        var root = temp.CreateSubdirectory("repo").FullName;
        var bin = temp.CreateSubdirectory("bin").FullName;
        var path = Environment.GetEnvironmentVariable("PATH");
        const string scope = "LIBERCODE_GIT_DIAGNOSTIC_FIXTURE";
        var previous = Environment.GetEnvironmentVariable(scope);
        var env = new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_TERMINAL_PROMPT"] = "0" };
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            var file = Path.Combine(root, "tracked.txt");
            File.WriteAllText(file, "local\n");
            Git("add", "--", "tracked.txt");
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", "core.hooksPath=/dev/null", "commit", "-qm", "fixture");
            var oid = Git("rev-parse", "HEAD");
            var shim = Path.Combine(bin, "git");
            // Preserve the real detached HEAD and exit status. Only the diagnostic stream
            // of the 1024-byte snapshot query changes, never the repository or stdout.
            File.WriteAllText(shim, """
                #!/bin/sh
                if [ "$PWD" = "$LIBERCODE_GIT_DIAGNOSTIC_FIXTURE" ] && [ "$#" = 3 ] &&
                   [ "$1" = rev-parse ] && [ "$2" = --verify ] && [ "$3" = HEAD ]; then
                    if [ -f ../over ]; then
                        printf '%1025s' '' >&2
                        : > ../over-seen
                    else
                        printf '%1024s' '' >&2
                        : > ../exact-seen
                    fi
                fi
                export GIT_ALLOW_PROTOCOL= GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null GIT_TERMINAL_PROMPT=0
                exec /usr/bin/git "$@"
                """ + "\n");
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable(scope, root);
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, root) is null, "the local checkout is selected");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 1020, Height = 690, Content = details };
            window.Show();
            vm.IsThreadDetailsOpen = true;
            vm.RefreshThreadDetails();
            var button = details.FindControl<Button>("BranchDropdownButton")!;
            Await(() => vm.IsDetailsGitAvailable && Shows("main"), "the attached branch is visible");

            Git("-c", "core.hooksPath=/dev/null", "switch", "--detach", oid);
            var indexPath = Path.Combine(root, ".git", "index");
            var index = File.ReadAllBytes(indexPath);
            var over = Path.Combine(temp.FullName, "over");
            File.WriteAllText(over, "");
            vm.RefreshThreadDetails();
            Await(() => File.Exists(Path.Combine(temp.FullName, "over-seen")) && vm.DetailsBranchName == "HEAD" &&
                (Shows("HEAD") || ShowsCommit()), "the detached refresh reached the bounded revision query");
            Require(vm.DetailsDetachedCommit is null && Shows("HEAD"),
                "over-budget Git stderr must not publish a detached snapshot even with valid stdout");

            File.Delete(Path.Combine(temp.FullName, "exact-seen"));
            File.Delete(over);
            vm.RefreshThreadDetails();
            Await(() => File.Exists(Path.Combine(temp.FullName, "exact-seen")) && vm.DetailsDetachedCommit == oid &&
                ShowsCommit(), "the same checkout publishes its exact identity at the inclusive diagnostic limit");
            Require(Git("rev-parse", "HEAD") == oid && Git("branch", "--show-current") == "" &&
                File.ReadAllBytes(indexPath).SequenceEqual(index) && File.ReadAllText(file) == "local\n",
                "neither read changes HEAD, the index or the working file");

            bool ShowsCommit() => Shows($"Detached HEAD · {oid[..12]}") || Shows($"游离 HEAD · {oid[..12]}");
            bool Shows(string label) => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == label &&
                button.GetVisualDescendants().OfType<BranchPathLabel>().Any(b => b.IsEffectivelyVisible && b.Text == label);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            Environment.SetEnvironmentVariable(scope, previous);
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var op = Task.Run(() => ProjectMachine.Local.RunAsync(root, "/usr/bin/git", args, limit.Token, environment: env));
            Await(() => op.IsCompleted, "local Git setup returned");
            var result = op.GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "temporary fixture Git command succeeded");
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Await(Func<bool> ready, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 9000) Pump(15);
            Require(ready(), message);
        }
    }
}
