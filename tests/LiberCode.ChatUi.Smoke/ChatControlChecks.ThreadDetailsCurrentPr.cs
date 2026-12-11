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
    internal static void ThreadDetailsCurrentPr()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var repo = Directory.CreateTempSubdirectory("libercode-current-pr-fixture-");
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
            Git("commit", "--allow-empty", "-qm", "base");
            Git("config", "remote.origin.url", "https://github.com/fixture/repo.git");
            Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
            Git("update-ref", "refs/remotes/origin/main", "HEAD");
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("branch", "--set-upstream-to=origin/main", "main");
            var calls = new ConcurrentQueue<string?>();
            var changeRemoteDuringLookup = false;
            var fake = new GitHubSourceControlService(new ProjectMachine(command: async (cwd, exe, args, input, environment, token) =>
            {
                if (exe == "git") return await ProjectMachine.Local.RunAsync(cwd, exe, args, token, input: input, environment: environment);
                Require(exe == "gh" && args.Take(2).SequenceEqual(new[] { "pr", "list" }) &&
                    args.Contains("github.com/fixture/repo"), "fixture allows only the scoped, fake read-only GH list");
                var position = Array.IndexOf(args.ToArray(), "--head");
                var head = position >= 0 ? args[position + 1] : null;
                calls.Enqueue(head);
                if (changeRemoteDuringLookup && head == "feature/own")
                    await ProjectMachine.Local.RunAsync(cwd, "git",
                        ["remote", "set-url", "origin", "https://github.com/fixture/different.git"], token, environment: environment);
                return (0, head switch
                {
                    "feature/own" => JsonSerializer.Serialize(new[] { Pull(218, "feature/own", "main", "OPEN", "foreign"), Pull(217, "feature/own", "main", "OPEN", "fixture") }),
                    "main" or null => JsonSerializer.Serialize(new[] { Pull(23, "main", "feature/target", "MERGED", "fixture") }),
                    _ => "[]"
                }, "");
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

            Refresh();
            Require(!anchor.IsEffectivelyVisible, "the default branch does not show its reverse merged PR");
            Git("switch", "-qc", "feature/from-main");
            Git("branch", "--set-upstream-to=origin/main", "feature/from-main");
            calls.Clear();
            Refresh();
            Require(!anchor.IsEffectivelyVisible && calls.IsEmpty,
                "a feature tracking the default performs no PR list and cannot inherit its PR");

            Git("switch", "-qc", "feature/own");
            Git("commit", "--allow-empty", "-qm", "independent feature");
            Git("update-ref", "refs/remotes/origin/feature/own", "HEAD");
            Git("branch", "--set-upstream-to=origin/feature/own", "feature/own");
            calls.Clear();
            Refresh();
            Require(anchor.IsEffectivelyVisible && anchor.DataContext is PullRequestItemViewModel { Number: 217, HeadRefName: "feature/own" } &&
                calls.ToArray().SequenceEqual(new[] { "feature/own" }),
                "only the published branch's exact own PR is visible and looked up");
            changeRemoteDuringLookup = true;
            calls.Clear();
            Refresh();
            Require(!anchor.IsEffectivelyVisible && calls.ToArray().SequenceEqual(new[] { "feature/own" }),
                "a same-branch result from an old fetch repository is discarded if the URL changes during lookup");
            Require(!File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")), "passive review never fetches");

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

        static object Pull(int number, string head, string basis, string state, string owner) => new
        {
            number, title = $"Fixture pull {number}", url = $"https://github.com/fixture/repo/pull/{number}", state,
            headRefName = head, baseRefName = basis,
            headRepository = new { name = "repo" }, headRepositoryOwner = new { login = owner }
        };

        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo.FullName, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
