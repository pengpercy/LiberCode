using System.Diagnostics;
using System.Reflection;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void WorktreeCleanupActivity()
    {
        var root = Directory.CreateTempSubdirectory("libercode-cleanup-thread-race-");
        MainWindowViewModel? model = null;
        SqliteOrchestrationEngine? store = null;
        const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var vmType = typeof(MainWindowViewModel);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var source = root.CreateSubdirectory("repo").FullName;
            Git("init", "-b", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(source, ".no-hooks"));
            File.WriteAllText(Path.Combine(source, "tracked.txt"), "disposable fixture only");
            Git("add", "--", ".");
            Git("commit", "-m", "seed");

            var storage = Path.Combine(root.FullName, "worktrees");
            var configuration = new ProjectConfiguration { WorktreeSettledDays = 1 };
            var project = new ProjectOption("race-project", "Cleanup fixture", "Local", source, configuration: configuration);
            var managed = Complete(new ManagedProjectWorktrees(storage)
                .CreateAsync(source, configuration, null, "only-fixture-branch", "main", deadline.Token));

            store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            var owner = store.CreateThread(project.Id, project.Name, "Original owner", Selection);
            var other = store.CreateThread(project.Id, project.Name, "Unrelated active conversation", Selection);
            var old = DateTimeOffset.UtcNow.AddDays(-5);
            store.WriteThreadUiStates([new(owner.ThreadId,
                new ThreadUiState(false, true, false, null, true, null, managed.Branch, managed.ProjectPath)
                { SettledAt = old })]);
            store.WriteManagedWorktree(project.Id, managed);
            var workspace = model = new MainWindowViewModel(store);
            workspace.Projects.Add(project);
            var ownerIndex = workspace.Threads.Select((item, index) => (item.ThreadId, index))
                .Single(item => item.ThreadId == owner.ThreadId).index;
            var settled = workspace.Threads[ownerIndex] with { LastActivityAt = old, IsSettled = true, Status = ThreadStatus.Idle };
            workspace.Threads[ownerIndex] = settled;
            workspace.ActiveThread = workspace.Threads.Single(thread => thread.ThreadId == other.ThreadId);
            var owners = (IEnumerable<ThreadRecord>)vmType.GetMethod("WorktreeThreads", privateInstance)!
                .Invoke(workspace, [managed.ProjectPath])!;
            Require(owners.Single().ThreadId == settled.ThreadId && settled.IsSettled,
                "the disposable clean checkout is owned by the eligible settled conversation");

            var relevantReads = 0;
            var removes = 0;
            var changed = false;
            var injected = new ProjectMachine(command: async (directory, executable, args, input, environment, token) =>
            {
                if (executable == "git" && args.Count >= 2 && args[0] == "worktree" && args[1] == "remove")
                {
                    Require(directory == source && args[^1] == managed.ProjectPath, "only the disposable fixture can be removed");
                    Interlocked.Increment(ref removes);
                }
                var result = await ProjectMachine.Local.RunAsync(directory, executable, args, token, input, environment);
                if (directory == managed.ProjectPath && executable == "git" && args.LastOrDefault() == "HEAD^{commit}" &&
                    Interlocked.Increment(ref relevantReads) == 2)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        workspace.Threads[ownerIndex] = settled with { IsSettled = false, LastActivityAt = DateTimeOffset.UtcNow };
                        changed = true;
                    }, DispatcherPriority.Normal, token);
                }
                return result;
            });
            vmType.GetField("_managedWorktrees", privateInstance)!
                .SetValue(workspace, new ManagedProjectWorktrees(storage, injected));
            var clean = vmType.GetMethod("CleanProjectWorktreeAsync", privateInstance, binder: null,
                types: [typeof(ProjectOption), typeof(ManagedProjectWorktree), typeof(bool), typeof(CancellationToken)], modifiers: null)!;
            var cleanup = (Task)clean.Invoke(workspace, [project, managed, true, deadline.Token])!;
            PumpUntil(cleanup);
            Exception? failure = null;
            try { cleanup.GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { failure = ex; }
            Require(changed && relevantReads >= 2, "thread settlement actually changed during real Git inspection");
            Require(failure is not null && removes == 0 &&
                File.Exists(Path.Combine(managed.ProjectPath, "tracked.txt")) &&
                Git("worktree", "list", "--porcelain").Contains("refs/heads/only-fixture-branch", StringComparison.Ordinal),
                "Automatic cleanup keeps a checkout if its owner changes during Git inspection");

            string Git(params string[] args)
            {
                var environment = new Dictionary<string, string>
                {
                    ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                    ["GIT_ALLOW_PROTOCOL"] = "file"
                };
                var result = Complete(ProjectMachine.Local.RunAsync(source, "git", args, deadline.Token, environment: environment));
                Require(result.ExitCode == 0, $"fixture Git must succeed: {result.StdErr}");
                return result.StdOut.Trim();
            }
        }
        finally
        {
            if (model is not null) vmType.GetMethod("CloseOrchestration", privateInstance)!.Invoke(model, null);
            store?.Dispose();
            root.Delete(recursive: true);
        }

        static T Complete<T>(Task<T> task)
        {
            PumpUntil(task);
            return task.GetAwaiter().GetResult();
        }

        static void PumpUntil(Task task)
        {
            var started = Stopwatch.StartNew();
            while (!task.IsCompleted && started.Elapsed < TimeSpan.FromSeconds(10)) Pump(10);
            Require(task.IsCompleted, "the disposable worktree fixture completed its operation");
        }
    }
}
