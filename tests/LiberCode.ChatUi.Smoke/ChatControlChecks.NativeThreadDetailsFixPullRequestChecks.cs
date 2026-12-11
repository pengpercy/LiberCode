using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeThreadDetailsFixPullRequestChecks()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fix-pr-checks-fixture", slug = "demo/view";
        const string remote = "https://github.com/demo/view.git", canonical = "https://github.com/demo/view/pull/1";
        const string draftA = "A's existing authored draft", draftB = "B's independent authored draft";
        const string failedName = "untrusted-check-name-not-draft-text";
        var temp = Directory.CreateTempSubdirectory("libercode-native-fix-pr-checks-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            var repo = temp.CreateSubdirectory("checkout").FullName;
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
            Git("config", "protocol.allow", "never");
            Git("remote", "add", "origin", remote);
            File.WriteAllText(Path.Combine(repo, "fixture.txt"), "main fixture");
            Git("add", "--", "fixture.txt");
            Git("commit", "-qm", "Main baseline");
            var originalHead = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/origin/main", originalHead);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("switch", "-qc", "feature/checks");
            Git("commit", "--allow-empty", "-qm", "Exact PR head");
            var prHead = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/origin/feature/checks", prHead);
            Git("switch", "-q", "main");
            var index = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
            var indexBytes = File.ReadAllBytes(index);
            var refs = Git("show-ref");
            var reads = new ConcurrentQueue<string[]>();
            var fake = new GitHubSourceControlService(new ProjectMachine(null, async (directory, executable, args, input, environment, token) =>
            {
                Require(ProjectMachine.Local.SamePath(directory, repo), "all metadata/local binding checks use the same disposable checkout");
                if (executable == "git")
                {
                    Require(args.All(arg => arg is not ("fetch" or "push" or "pull" or "merge" or "worktree" or "switch" or "checkout")),
                        "the binding lookup uses only local read-only Git");
                    var restricted = environment?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? new Dictionary<string, string>();
                    restricted["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                    restricted["GIT_CONFIG_NOSYSTEM"] = "1";
                    restricted["GIT_ALLOW_PROTOCOL"] = "";
                    restricted["GIT_OPTIONAL_LOCKS"] = "0";
                    return await ProjectMachine.Local.RunAsync(directory, executable, args, token, input: input, environment: restricted);
                }
                Require(executable == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) && args.Contains("github.com/demo/view"),
                    "the fixture supplies only scoped read-only metadata; no real gh executable runs");
                reads.Enqueue(args.ToArray());
                if (args.Contains("--head")) return (0, "[]", "");
                return (0, JsonSerializer.Serialize(new[] { Pull(1, "Needs checks fixed", failedName, "COMPLETED", "FAILURE"),
                    Pull(2, "Passing checks", "passing", "COMPLETED", "SUCCESS"),
                    Pull(3, "Pending checks", "pending", "IN_PROGRESS", "") }), "");
            }));
            var file = Path.Combine(temp.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(file);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            store.WriteSetting($"project.location:{project}", repo);
            var a = store.CreateThread(project, "Fixture", "Needs PR follow-up", Selection);
            var b = store.CreateThread(project, "Fixture", "Independent conversation", Selection);
            store.WriteComposerDraft(a.ThreadId, draftA);
            store.WriteComposerDraft(b.ThreadId, draftB);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var initialOwners = observer.ListThreads().Select(x => x.ThreadId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var window = new MainWindow { Width = 1450, Height = 930, DataContext = vm };
            try
            {
                window.Show();
                Pump(160);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                Open(b.ThreadId);
                Require(input.Text == draftB, "native B has its exact independent SQLite draft");
                Open(a.ThreadId);
                Await(() => input.Text == draftA, "real sidebar A activates its authored draft before any PR action");
                var detailsToggle = window.FindControl<Button>("ClosedPanelDetailsButton")!;
                Require(detailsToggle.IsEffectivelyVisible, "the actual Thread Details button is available with the inspector closed");
                Click(window, detailsToggle);
                var details = (ThreadDetails)window.FindControl<Border>("DetailsPane")!.Child!;
                Await(() => vm.IsThreadDetailsOpen && vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main",
                    "actual Thread Details settles on the bound project and native A visit");
                ClickButton(details.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                    ReferenceEquals(x.Command, vm.LoadDetailsRecentPullRequestsCommand)));
                Await(() => vm.HasDetailsPullRequests && vm.HasMoreDetailsPullRequests,
                    "Thread Details loads scoped offline PR list metadata");
                var more = details.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                    ReferenceEquals(x.Command, vm.ToggleMoreDetailsPullRequestsCommand));
                ClickButton(more);
                Await(() => vm.VisibleDetailsPullRequests.Select(x => x.Number).Order().SequenceEqual([1, 2, 3]) &&
                    details.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible &&
                        ReferenceEquals(x.Command, vm.SelectPullRequestCommand) && x.CommandParameter is PullRequestItemViewModel { Number: 1 }),
                    "the native failed, passing and pending PR rows are displayed before testing Fix");
                var fix = FindFix(1);
                Require(fix is { IsEffectivelyEnabled: true },
                    "the native failing PR row provides Fix in this conversation's Composer instead of opening a new thread");
                Require(FindFix(2) is not { IsEffectivelyEnabled: true } && FindFix(3) is not { IsEffectivelyEnabled: true },
                    "passing and still-pending checks do not offer the failing-check draft action");
                Require(reads.Any(args => args.Any(arg => arg.Split(',').Contains("headRefOid") &&
                    arg.Split(',').Contains("headRepository") && arg.Split(',').Contains("headRepositoryOwner"))),
                    "the native list requests exact local head/repository evidence before enabling Fix");
                var readCount = reads.Count;
                var capturedCommand = fix!.Command!;
                var capturedRow = fix.CommandParameter;
                ClickButton(fix);
                Await(() => input.Text is { } text && text.Contains(canonical, StringComparison.Ordinal) &&
                    observer.ReadComposerDraft(a.ThreadId) == text,
                    "actual Fix persists exact canonical PR context into this same Composer");
                var newA = input.Text!;
                Require(newA.StartsWith(draftA, StringComparison.Ordinal) && !newA.Contains(failedName, StringComparison.Ordinal) &&
                    vm.ActiveThread?.ThreadId == a.ThreadId && observer.ReadComposerDraft(b.ThreadId) == draftB &&
                    observer.ListThreads().Select(x => x.ThreadId).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(initialOwners) &&
                    observer.GetThread(a.ThreadId)!.Turns.Count == 0 && observer.GetThread(b.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && reads.Count == readCount,
                    "Fix appends only to A without untrusted checks text, creating a thread, sending, or another provider lookup");
                Open(b.ThreadId);
                Await(() => input.Text == draftB, "B still displays its exact independent draft");
                if (capturedCommand.CanExecute(capturedRow)) capturedCommand.Execute(capturedRow);
                Pump(180);
                Require(observer.ReadComposerDraft(b.ThreadId) == draftB && observer.ReadComposerDraft(a.ThreadId) == newA,
                    "a delayed command from A cannot retarget the active B draft");
                Require(Git("rev-parse", "HEAD") == originalHead && Git("show-ref") == refs &&
                    File.ReadAllBytes(index).SequenceEqual(indexBytes) && !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                    "preparing a PR follow-up changes no Git checkout, refs, index, or fetch state");

                Button? FindFix(int id) => details.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.Name == "DetailsFixPullRequestChecksButton" && x.DataContext is PullRequestItemViewModel p && p.Number == id);
                void ClickButton(Button button) { button.BringIntoView(); Pump(60); Click(window, button); }
                void Open(string id)
                {
                    ClickButton(sidebar.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                        x.Classes.Contains("threadRow") && x.DataContext is ThreadRow row && row.Thread.ThreadId == id));
                    Await(() => vm.ActiveThread?.ThreadId == id, "the native sidebar selects the exact intended thread");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            object Pull(int number, string title, string check, string status, string conclusion) => new
            {
                number, title, state = "OPEN", url = $"https://github.com/{slug}/pull/{number}", baseRefName = "main",
                headRefName = "feature/checks", headRefOid = prHead, headRepository = new { nameWithOwner = slug },
                headRepositoryOwner = new { login = "demo" }, statusCheckRollup = new[] { new { name = check, status, conclusion } }
            };
            string Git(params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                    environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                        ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" }))
                    .GetAwaiter().GetResult();
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally { temp.Delete(recursive: true); }
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 320 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
