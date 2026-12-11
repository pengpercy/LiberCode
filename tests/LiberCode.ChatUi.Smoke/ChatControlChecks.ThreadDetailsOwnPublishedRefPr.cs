using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadDetailsOwnPublishedRefPr()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var repo = Directory.CreateTempSubdirectory("libercode-plain-push-pr-fixture-");
        var prior = Environment.GetEnvironmentVariable("GH_REPO");
        var priorHost = Environment.GetEnvironmentVariable("GH_HOST");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Environment.SetEnvironmentVariable("GH_HOST", null);
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo.FullName, ".git", "no-hooks"));
            File.WriteAllText(Path.Combine(repo.FullName, "base.txt"), "base\n");
            Git("add", "--", "base.txt");
            Git("commit", "-qm", "base");
            Git("config", "remote.origin.url", "https://github.com/fixture/repo.git");
            Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
            Git("update-ref", "refs/remotes/origin/main", "HEAD");
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("branch", "--set-upstream-to=origin/main", "main");
            const string branch = "feature/pushed-plain", own = "refs/remotes/origin/feature/pushed-plain";
            const string expectedUrl = "https://github.com/fixture/repo/pull/88";
            var baseTip = Git("rev-parse", "refs/remotes/origin/main");
            Git("switch", "-qc", branch);
            Git("branch", "--set-upstream-to=origin/main", branch);
            Git("commit", "--allow-empty", "-qm", "feature before plain push");
            var topic = Git("rev-parse", "HEAD");
            var calls = new ConcurrentQueue<string?>();
            var moveOwnDuringLookup = false;
            var fake = new GitHubSourceControlService(new ProjectMachine(command: async (cwd, exe, args, input, environment, ct) =>
            {
                Require(ProjectMachine.Local.SamePath(cwd, repo.FullName), "only the disposable checkout can be read");
                if (exe == "git")
                {
                    Require(args.Count > 0 && args[0] is "remote" or "config" or "rev-parse", "fixture metadata reads Git scope only");
                    return await ProjectMachine.Local.RunAsync(cwd, exe, args, ct, input: input, environment: environment);
                }
                Require(exe == "gh" && args.Take(2).SequenceEqual(new[] { "pr", "list" }) && args.Contains("github.com/fixture/repo"),
                    "the only provider transport is an inert read-only scoped PR list");
                var position = Array.IndexOf(args.ToArray(), "--head");
                var head = position >= 0 && position + 1 < args.Count ? args[position + 1] : null;
                calls.Enqueue(head);
                if (moveOwnDuringLookup && head == branch)
                {
                    var moved = await ProjectMachine.Local.RunAsync(repo.FullName, "git", ["update-ref", own, baseTip, topic], ct,
                        environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "" });
                    Require(moved.ExitCode == 0, "the fixture changed only its local tracking ref during lookup");
                }
                return (0, head == branch ? JsonSerializer.Serialize(new[] { new
                {
                    number = 88, title = "Pushed without -u", url = expectedUrl, state = "OPEN",
                    headRefName = branch, baseRefName = "main", headRefOid = topic,
                    headRepository = new { nameWithOwner = "fixture/repo" }, headRepositoryOwner = new { login = "fixture" }
                } }) : "[]", "");
            }));
            var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var version = typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!;
            var refresh = typeof(MainWindowViewModel).GetMethod("LoadThreadDetailsGitAndPrAsync", hidden)!;
            var view = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 480, Height = 650, Content = view };
            window.Show();
            Pump(120);
            var anchor = view.FindControl<Button>("ThreadDetailsCurrentBranchPullRequest")
                ?? throw new InvalidOperationException("Thread details includes a dedicated current-branch PR status control");

            Require(Git("rev-parse", "--symbolic-full-name", "@{upstream}") == "refs/remotes/origin/main",
                "the fixture feature inherits the default upstream");
            Refresh();
            Require(!anchor.IsEffectivelyVisible && calls.IsEmpty, "an unpublished feature inheriting main causes no PR lookup");

            // Real plain push, but only to an owned bare repository via file://.
            // Restore inert hosting metadata before the injected read-only service runs.
            var bare = Path.Combine(repo.FullName, ".git", "inert-bare");
            Git("init", "--bare", "-qb", "main", bare);
            Git("remote", "set-url", "origin", new Uri(bare).AbsoluteUri);
            RunGit("file", "push", "origin", "refs/heads/" + branch + ":refs/heads/" + branch);
            Require(Git("rev-parse", own) == topic, "plain push left the exact own-name tracking ref on disk");
            Git("remote", "set-url", "origin", "https://github.com/fixture/repo.git");
            var index = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = File.ReadAllBytes(index);
            var refs = Git("show-ref");
            Refresh();
            Require(anchor.IsEffectivelyVisible && anchor.DataContext is PullRequestItemViewModel
                { Number: 88, HeadRefName: branch, Url: expectedUrl } && calls.ToArray().SequenceEqual(new[] { branch }),
                "the published own-name ref shows its exact PR, without querying upstream main");
            Require(Git("show-ref") == refs && Git("rev-parse", "--symbolic-full-name", "@{upstream}") == "refs/remotes/origin/main" &&
                File.ReadAllBytes(index).SequenceEqual(indexBytes) && !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")),
                "display does not change the ref, upstream, index, or fetch record");

            calls.Clear();
            moveOwnDuringLookup = true;
            Refresh();
            Require(!anchor.IsEffectivelyVisible && calls.ToArray().SequenceEqual(new[] { branch }) && Git("rev-parse", own) == baseTip,
                "a feature PR response captured before the own-name ref moved is not displayed");
            moveOwnDuringLookup = false;
            calls.Clear();
            Git("update-ref", "-d", own);
            Refresh();
            Require(!anchor.IsEffectivelyVisible && calls.IsEmpty && Git("rev-parse", "HEAD") == topic,
                "removing the own-name tracking ref restores the no-lookup rule without changing checkout");

            void Refresh()
            {
                var run = (Task)refresh.Invoke(vm, [repo.FullName, (int)version.GetValue(vm)!,
                    Array.Empty<KeyValuePair<string, ThreadUiState>>()])!;
                var clock = Stopwatch.StartNew();
                while (!run.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
                Require(run.IsCompletedSuccessfully, "the native branch view finishes the synthetic lookup");
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            Environment.SetEnvironmentVariable("GH_REPO", prior);
            Environment.SetEnvironmentVariable("GH_HOST", priorHost);
            repo.Delete(recursive: true);
        }

        string Git(params string[] args) => RunGit("", args);

        string RunGit(string transport, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = transport, ["GIT_OPTIONAL_LOCKS"] = "0",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
