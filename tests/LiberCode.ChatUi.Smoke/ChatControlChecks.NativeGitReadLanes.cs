using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeGitReadLanes()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var temp = Directory.CreateTempSubdirectory("lc-details-read-lanes-");
        var root = temp.CreateSubdirectory("active").FullName;
        var previous = temp.CreateSubdirectory("previous").FullName;
        var env = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_TERMINAL_PROMPT"] = "0" };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var finished = 0;
        var foreground = 0;
        var pending = new List<Task>();
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            foreach (var checkout in new[] { root, previous })
            {
                Git(checkout, "init", "-qb", checkout == root ? "main" : "prior");
                Git(checkout, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c",
                    "commit.gpgsign=false", "-c", "core.hooksPath=/dev/null", "commit", "--allow-empty", "-qm", "fixture");
            }
            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, root) is null, "the local checkout owns Details");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 520, Height = 770, Content = details };
            window.Show();
            Await(() => vm.IsDetailsGitAvailable && vm.DetailsBranches.Contains("main"), "initial branch list");
            Git(root, "branch", "fresh-local");
            Require(!vm.DetailsBranches.Contains("fresh-local"), "the new local branch is not yet projected");

            // Hold only the previous checkout's first read at the launch boundary.
            // All results, including the foreground picker, come from real Git.
            var backend = new GitWorkspaceService(new ProjectMachine(command: async (cwd, exe, args, input, environment, token) =>
            {
                var branch = exe == "git" && args.SequenceEqual(["rev-parse", "--abbrev-ref", "HEAD"]);
                if (branch && cwd == previous)
                {
                    Interlocked.Increment(ref started);
                    await release.Task.WaitAsync(token);
                }
                var result = await ProjectMachine.Local.RunAsync(cwd, exe, args, token, input, environment);
                if (branch && result.ExitCode == 0)
                {
                    if (cwd == previous && result.StdOut.Trim() == "prior") Interlocked.Increment(ref finished);
                    if (cwd == root && result.StdOut.Trim() == "main") Interlocked.Increment(ref foreground);
                }
                return result;
            }));
            typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!.SetValue(vm, backend);
            var refresh = typeof(MainWindowViewModel).GetMethod("LoadThreadDetailsGitAndPrAsync", hidden)!;
            var version = (int)typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!.GetValue(vm)!;
            // Invoke the actual refresh body up to its first await. No scheduler
            // sleep or guess about when three Task.Run callbacks have started.
            for (var i = 0; i < 3; i++)
                pending.Add((Task)refresh.Invoke(vm, [previous, version - 1, Array.Empty<KeyValuePair<string, ThreadUiState>>()])!);
            Await(() => Volatile.Read(ref started) >= 2, "two background Git reads entered");
            Require(Volatile.Read(ref started) == 2 && pending.All(job => !job.IsCompleted),
                "the third background Details read must wait outside the Git launcher");

            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            Require((window.InputHitTest(Center(picker, window)) as Visual)?.FindAncestorOfType<Button>(includeSelf: true) == picker,
                "the branch button is the pointer target");
            Click(window, picker);
            Await(() => picker.Flyout is Flyout { IsOpen: true, Content: StackPanel panel } &&
                panel.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && b.Content is "fresh-local"),
                "a new local branch appears in the open picker while background Git is blocked");
            Require(Volatile.Read(ref foreground) > 0 && Volatile.Read(ref started) == 2 &&
                Volatile.Read(ref finished) == 0 && pending.All(job => !job.IsCompleted),
                "the picker actually read the active checkout without borrowing a background slot");
            release.SetResult();
            Await(() => pending.All(job => job.IsCompletedSuccessfully), "all three refreshes finished");
            Pump(60);
            Require(Volatile.Read(ref finished) == 3 && vm.DetailsBranchName == "main" &&
                vm.DetailsBranches.Contains("fresh-local") && !vm.DetailsBranches.Contains("prior"),
                "queued reads drain once and late snapshots cannot replace the active branch");
            picker.Flyout!.Hide();
        }
        finally
        {
            release.TrySetResult();
            var watch = Stopwatch.StartNew();
            while (pending.Any(job => !job.IsCompleted) && watch.ElapsedMilliseconds < 9500) Pump(15);
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        void Git(string cwd, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var work = ProjectMachine.Local.RunAsync(cwd, "/usr/bin/git", args, timeout.Token, environment: env);
            Await(() => work.IsCompleted, "fixture setup returned");
            Require(work.GetAwaiter().GetResult().ExitCode == 0, "temporary local Git setup succeeded");
        }

        static void Await(Func<bool> ready, string message)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.ElapsedMilliseconds < 5000) Pump(15);
            Require(ready(), message);
        }
    }
}
