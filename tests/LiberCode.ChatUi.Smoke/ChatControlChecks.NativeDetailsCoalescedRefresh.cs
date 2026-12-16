using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDetailsCoalescedRefresh()
    {
        // Frozen VcsStatusBroadcaster.test.ts:471, case 5c5763852299a74d.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("details-trailing-read-");
        var repo = root.CreateSubdirectory("repo").FullName;
        var tracked = Path.Combine(repo, "tracked.txt");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRead = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var diffs = new ConcurrentQueue<string>();
        var branchStarts = 0;
        var diffStarts = 0;
        var activeReads = 0;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Run("init", "-qb", "fixture");
            File.WriteAllText(tracked, "original\n");
            Run("add", "--", "tracked.txt");
            Run("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", $"core.hooksPath={Path.Combine(root.FullName, "no-hooks")}", "commit", "-qm", "fixture");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            workspace = new MainWindowViewModel(store);
            var owner = workspace;
            Require(AddLocalProjectFixture(owner, repo) is null && owner.DraftProject is not null,
                "the disposable Git working copy is selected");
            owner.ActiveThread = null;
            var hook = new ProjectMachine(command: async (cwd, exe, args, input, environment, cancellation) =>
            {
                if (exe != "git" || !ProjectMachine.Local.SamePath(cwd, repo))
                    throw new InvalidOperationException("Only local Git reads from the fixture checkout are allowed.");
                Interlocked.Increment(ref activeReads);
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
                    linked.Token.ThrowIfCancellationRequested();
                    if (args.SequenceEqual(["rev-parse", "--abbrev-ref", "HEAD"]))
                        Interlocked.Increment(ref branchStarts);
                    var statusRead = args.Contains("--no-relative") && args.Contains("--find-renames") && args.Contains("--raw") && args.Contains("--numstat") && args.Contains("-z");
                    var ordinal = statusRead ? Interlocked.Increment(ref diffStarts) : 0;
                    var result = await ProjectMachine.Local.RunAsync(repo, "git", args, linked.Token, input: input,
                        environment: LocalEnvironment(environment));
                    if (statusRead)
                    {
                        if (result.ExitCode != 0) throw new InvalidOperationException(result.StdErr);
                        diffs.Enqueue(result.StdOut);
                        if (ordinal == 1)
                        {
                            firstRead.TrySetResult(result.StdOut);
                            await release.Task.WaitAsync(linked.Token);
                        }
                    }
                    return result;
                }
                finally { Interlocked.Decrement(ref activeReads); }
            });
            var vmType = typeof(MainWindowViewModel);
            vmType.GetField("_gitWorkspace", hidden)!.SetValue(owner, new GitWorkspaceService(hook));

            var details = new ThreadDetails { DataContext = owner };
            window = new Window { Width = 440, Height = 900, Content = details };
            window.Show(); // The actual Details visual attach requests the first snapshot.
            Await(() => firstRead.Task.IsCompletedSuccessfully, "mounted Details starts the exact real local Git metadata summary");
            Require(firstRead.Task.Result.Length == 0 && Volatile.Read(ref branchStarts) == 1,
                "the held first Git snapshot is clean, with a single local load");
            File.AppendAllText(tracked, "fresh-a\nfresh-b\n");

            // Green can await the same request used by the public entry point. The old
            // build lacks a receipt, so join its actual read starts and results instead.
            var withReceipt = vmType.GetMethod("RequestThreadDetailsRefreshAsync", hidden, []);
            var second = Refresh();
            var third = Refresh();
            release.TrySetResult();
            if (second is not null && third is not null)
                Await(() => second.IsCompletedSuccessfully && third.IsCompletedSuccessfully,
                    "both refresh callers reach their local-publication receipts");
            else
                Await(() => Volatile.Read(ref branchStarts) >= 3 && diffs.Count >= 3,
                    "baseline completes all independently queued real Git reads");

            Await(() => details.GetVisualDescendants().OfType<Button>().Any(button =>
                    Equals(button.CommandParameter, "Diff") && button.IsEffectivelyVisible &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "+2") &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "-0")),
                "the mounted Details Changes row renders fresh +2/-0");
            var observed = diffs.ToArray();
            Require(Volatile.Read(ref branchStarts) == 2 && observed.Length == 2 &&
                    observed[0].Length == 0 &&
                    observed[1].Contains("2\t0\ttracked.txt\0", StringComparison.Ordinal) &&
                    !observed[1].Contains("fresh-a", StringComparison.Ordinal) && !observed[1].Contains("fresh-b", StringComparison.Ordinal),
                $"both queued requests share the one fresh Git read; got {branchStarts} starts and {observed.Length} diffs");
            Console.WriteLine("Native Details renders a fresh shared trailing Git read after the held clean snapshot.");

            Task? Refresh()
            {
                if (withReceipt is not null) return (Task?)withReceipt.Invoke(owner, null);
                owner.RefreshThreadDetails();
                return null;
            }
        }
        finally
        {
            release.TrySetResult();
            lifetime.Cancel();
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            var drain = Stopwatch.StartNew();
            while (Volatile.Read(ref activeReads) != 0 && drain.Elapsed < TimeSpan.FromSeconds(2)) Pump(10);
            store.Dispose();
            if (Volatile.Read(ref activeReads) == 0) root.Delete(recursive: true);
        }

        void Run(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, lifetime.Token,
                environment: LocalEnvironment(null))).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
        }

        static Dictionary<string, string> LocalEnvironment(IReadOnlyDictionary<string, string>? environment)
        {
            var result = environment?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
            result["GIT_ALLOW_PROTOCOL"] = "file";
            result["GIT_CONFIG_NOSYSTEM"] = "1";
            result["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            return result;
        }

        static void Await(Func<bool> condition, string message)
        {
            var deadline = Stopwatch.StartNew();
            while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(7)) Pump(10);
            Require(condition(), message);
        }
    }
}
