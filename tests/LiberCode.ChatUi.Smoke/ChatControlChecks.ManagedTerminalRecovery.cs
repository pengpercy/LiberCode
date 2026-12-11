using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ManagedTerminalRecovery()
    {
        // The real native launcher runs only true, not the user's shell or profile.
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/usr/bin/true")) return;
        var root = Directory.CreateTempSubdirectory("libercode-terminal-restore-");
        var previousShell = Environment.GetEnvironmentVariable("SHELL");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var previousRepository = Environment.GetEnvironmentVariable("GH_REPO");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Environment.SetEnvironmentVariable("SHELL", "/usr/bin/true");
        Environment.SetEnvironmentVariable("HOME", root.FullName);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var vmType = typeof(MainWindowViewModel);
        MainWindowViewModel? workspace = null;
        SqliteOrchestrationEngine? store = null;
        try
        {
            var repo = root.CreateSubdirectory("repo").FullName;
            Git("init", "-b", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "core.hooksPath", Path.Combine(repo, ".no-hooks"));
            Git("config", "commit.gpgsign", "false");
            File.WriteAllText(Path.Combine(repo, "fixture.txt"), "disposable checkout\n");
            Git("add", "--", ".");
            Git("commit", "-m", "fixture");
            var storage = Path.Combine(root.FullName, "worktrees");
            var manager = new ManagedProjectWorktrees(storage);
            var record = Complete(manager.CreateAsync(repo, new ProjectConfiguration(), null, "fixture/recovered",
                "main", deadline.Token));
            Await(manager.RemoveAsync(record, new ProjectConfiguration(), allowCustomCommand: false, deadline.Token));
            Require(!Directory.Exists(record.ProjectPath), "fixture starts with a recorded but absent Git checkout");

            store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            const string projectId = "terminal-recovery-project";
            store.WriteSetting("project.location:" + projectId, repo);
            var thread = store.CreateThread(projectId, "Recovery fixture", "Recover terminal", Selection);
            store.WriteThreadUiStates([new(thread.ThreadId,
                new ThreadUiState(false, false, false, null, true, null, record.Branch, record.ProjectPath))]);
            store.WriteManagedWorktree(projectId, record);
            var vm = workspace = new MainWindowViewModel(store);
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var machine = new ProjectMachine(command: async (path, executable, args, input, environment, ct) =>
            {
                if (executable == "git" && args.Count > 1 && args[0] == "worktree" && args[1] == "add")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ct);
                }
                return await ProjectMachine.Local.RunAsync(path, executable, args, ct, input, environment);
            });
            vmType.GetField("_managedWorktrees", hidden)!.SetValue(vm, new ManagedProjectWorktrees(storage, machine));
            var gate = (SemaphoreSlim)vmType.GetField("_worktreeMaintenance", hidden)!.GetValue(vm)!;
            vm.DockTerminalCommand.Execute(null);
            SpinUntil(() => entered.Task.IsCompleted, 2600);
            Require(entered.Task.IsCompleted,
                "Opening a terminal starts recovery of its exact managed checkout first");
            Require(vm.Terminals.Count == 0 && gate.CurrentCount == 0 &&
                !File.Exists(Path.Combine(record.ProjectPath, "fixture.txt")),
                "no terminal starts during the held managed-checkout restore");
            vm.DockTerminalCommand.Execute(null);
            Require(vm.Terminals.Count == 0 && gate.CurrentCount == 0,
                "a second open cannot mistake a newly created directory for a ready checkout");
            release.TrySetResult();
            SpinUntil(() => vm.ActiveTerminal is not null, 7000);
            var tab = vm.ActiveTerminal;
            Require(tab is not null && Directory.Exists(record.ProjectPath) && vm.Terminals.Count == 1,
                "repeated opens wait for one restore and one terminal launch");
            var launch = (Task<InteractivePtySession>?)typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab);
            Require(launch is not null, "the restored terminal has one real local PTY launch");
            var ready = Complete(launch!);
            Require(ready.WorkingDirectory == record.ProjectPath && tab!.WorkingDirectory == record.ProjectPath &&
                File.Exists(Path.Combine(record.ProjectPath, "fixture.txt")),
                "the actual local terminal starts in the restored checkout, not the home directory");

            void Git(params string[] args)
            {
                var op = Complete(ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token, environment:
                    new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null",
                        ["GIT_ALLOW_PROTOCOL"] = "file" }));
                Require(op.ExitCode == 0, $"fixture Git succeeds: {op.StdErr}");
            }
        }
        finally
        {
            release.TrySetResult();
            if (workspace is not null) vmType.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            Environment.SetEnvironmentVariable("SHELL", previousShell);
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("GH_REPO", previousRepository);
            root.Delete(recursive: true);
        }

        static T Complete<T>(Task<T> task) { Await(task); return task.GetAwaiter().GetResult(); }
        static void Await(Task task)
        {
            SpinUntil(() => task.IsCompleted, 8000);
            Require(task.IsCompleted, "the disposable restore fixture completed");
            task.GetAwaiter().GetResult();
        }

        static void SpinUntil(Func<bool> check, int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (!check() && clock.ElapsedMilliseconds < milliseconds) Pump(10);
        }
    }
}
