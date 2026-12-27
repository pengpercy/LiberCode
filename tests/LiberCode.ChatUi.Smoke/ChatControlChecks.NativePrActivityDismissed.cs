using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Known dismissed review is validated, then omitted from passive Activity.
    // One synthetic already-authorized local PR list observation only.
    internal static void NativePrActivityDismissed()
    {
        var priorRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var priorHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            RunNativePrActivityDismissed();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", priorRepo);
            Environment.SetEnvironmentVariable("GH_HOST", priorHost);
        }
    }

    private static void RunNativePrActivityDismissed()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        const string originalOrigin = "https://github.com/owner/reviews.git";
        Git("init", "-q", "-b", "main", "--template=");
        Git("remote", "add", "origin", originalOrigin);
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:pr-activity-review-fixture", checkout);
        var thread = store.CreateThread("pr-activity-review-fixture", "Fixture", "Review activity", Selection);
        var peer = store.CreateThread("pr-activity-review-fixture", "Fixture", "Peer review visit", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Keep unsent draft.");
        store.WriteComposerDraft(peer.ThreadId, "Keep peer draft.");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                .All(key => Environment.GetEnvironmentVariable(key) is null),
            "private fixture denies all Git transport and external credentials/updates");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider authority");
        var reads = 0;
        // IDs and body evidence remain distinct; the omitted event is still
        // required to be complete and valid in the production roster parser.
        const string response = """
            [
              {"number":11,"title":"Dismissed fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/11",
               "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
               "reviews":[
                 {"id":"r2","author":{"login":"approval-reviewer"},"body":"   ","state":"APPROVED","submittedAt":"2026-07-06T00:00:00Z"},
                 {"id":"rd","author":{"login":"dismissed-reviewer"},"body":"never mount dismissed body","state":"DISMISSED","submittedAt":"2026-07-05T00:00:00Z"},
                 {"id":"r1","author":{"login":"change-reviewer"},"body":"first","state":"CHANGES_REQUESTED","submittedAt":"2026-07-03T00:00:00Z"}]},
              {"number":22,"title":"Ordinary baseline","state":"OPEN","url":"https://github.com/owner/reviews/pull/22",
               "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
               "reviews":[{"id":"r1","author":{"login":"text-review"},"body":"baseline","state":"COMMENTED","submittedAt":"2026-07-03T00:00:00Z"}]},
              {"number":33,"title":"Unknown fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/33",
               "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
               "reviews":[{"id":"r1","author":{"login":"otherwise-valid"},"body":"must not survive invalid roster","state":"COMMENTED","submittedAt":"2026-07-03T00:00:00Z"},
                          {"id":"rd","author":{"login":"unknown-review"},"body":"unknown","state":"UNKNOWN","submittedAt":"2026-07-05T00:00:00Z"}]},
              {"number":44,"title":"Duplicate fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/44",
               "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
               "reviews":[{"id":"r1","author":{"login":"otherwise-valid"},"body":"must not survive invalid roster","state":"COMMENTED","submittedAt":"2026-07-03T00:00:00Z"},
                          {"id":"r1","author":{"login":"dismissed-review"},"body":"duplicate","state":"DISMISSED","submittedAt":"2026-07-05T00:00:00Z"}]},
              {"number":55,"title":"Malformed fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/55",
               "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
               "reviews":[{"id":"r1","author":{"login":"otherwise-valid"},"body":"must not survive invalid roster","state":"COMMENTED","submittedAt":"2026-07-03T00:00:00Z"},
                          {"id":"rd","author":{"login":"dismissed-review"},"body":"malformed","state":"DISMISSED","submittedAt":"2026-07-05"}]}
            ]
            """;
        var fake = new GitHubSourceControlService(new ProjectMachine(command: (directory, exe, args, input, env, token) =>
        {
            Require(directory == checkout, "exact local synthetic checkout only");
            if (exe == "git")
            {
                Require(args.SequenceEqual(["remote", "-v"]) || args.SequenceEqual(["rev-parse", "--show-toplevel"]) ||
                    args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp",
                    "only existing local read-only repository metadata probes");
                return ProjectMachine.Local.RunAsync(directory, exe, args, token, input, env);
            }
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.TakeLast(2).SequenceEqual(["--repo", "github.com/owner/reviews"]) &&
                args.Any(arg => arg.Split(',').Contains("reviews")),
                "only existing already-bound synthetic PR list adapter, never real gh or network");
            Interlocked.Increment(ref reads);
            return Task.FromResult((0, response, ""));
        }));
        typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 800, Height = 850, Content = panel };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            window.Show(); window.Activate(); Pump(140);
            Click(window, ButtonMatching(button => Equals(button.CommandParameter, "PR")));
            Await(() => vm.SelectedPullRequest?.Number == 11 && vm.InspectorRecentPullRequests.Count == 5,
                "actual verified native PR list contains all private synthetic rows");
            var first = vm.SelectedPullRequest!;
            Open(22); Activity(); Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["baseline", "second"]) && OwnedRows(),
                "existing valid ordinary review and issue comment both visibly mount");
            Open(11); Activity(); Oldest();
            Require(ReferenceEquals(vm.SelectedPullRequest, first) &&
                first.Comments is [{ Body: "second", Author: "issue-comment" }] &&
                first.Model.ReviewVerdicts is { Count: 2 } verdicts &&
                verdicts.Select(row => (row.Reviewer, row.Approved)).OrderBy(row => row.Reviewer, StringComparer.Ordinal)
                    .SequenceEqual(new[] { ("approval-reviewer", true), ("change-reviewer", false) }) &&
                first.Model.BodyReviewFindings is [{ Id: "r1", Body: "first" }],
                "exact issue comment, independent approved/request verdicts and body finding unchanged by dismissed observation");
            Await(() => Mounted().Any(row => row.Body == "second") && OwnedRows(), "actual mounted exact selected Activity retains ordinary issue comment");
            Require(Immutable() && reads == 1 && launches.Count == 0, "one owned synthetic observation and unmodified independent drafts");
            Console.WriteLine("Native PR dismissed preflight: real selected Activity, ordinary baseline and exact existing verdict/body evidence.");
            if (Mounted().Select(row => row.Body).SequenceEqual(["second"]) &&
                !VisibleText("已批准", "Approved") && !VisibleText("要求修改", "Changes requested"))
                Console.WriteLine("Native PR dismissed old outcome: known dismissed review erases all other valid mounted review events.");
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]) && OwnedRows(),
                "native PR dismissed red: known dismissed review must not erase other valid ordinary review events");
            Require(VisibleText("已批准", "Approved") && VisibleText("要求修改", "Changes requested") &&
                Mounted().Select(row => row.Author).SequenceEqual(["change-reviewer", "issue-comment", "approval-reviewer"]) &&
                !Mounted().Any(row => row.Author == "dismissed-reviewer" || row.Body.Contains("dismissed", StringComparison.Ordinal)) &&
                !panel.FindControl<ItemsControl>("PrActivityCommentRows")!.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Text == "never mount dismissed body"),
                "valid mounted literal review states preserve chronology and omitted dismissed state/body is never displayed");
            Click(window, ButtonMatching(button => button.Name == "PrActivitySortButton"));
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["", "second", "first"]) && OwnedRows(),
                "actual reverse Activity sort preserves only the remaining exact rows");
            foreach (var number in new[] { 33, 44, 55 })
            {
                Open(number); Activity(); Oldest();
                Await(() => Mounted().Select(row => row.Body).SequenceEqual(["second"]) && OwnedRows(),
                    "unknown state, duplicate dismissed id, and malformed dismissed timestamp still reject whole transient roster");
                Require(!VisibleText("评论", "Comment") && vm.VisiblePrActivityComments.Count == 1,
                    "invalid roster cannot admit otherwise-valid review event");
            }
            Open(11); Activity(); Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]) && OwnedRows(),
                "current owned original row reopens exact valid events from existing observation");
            Click(window, ButtonMatching(button => Equals(button.CommandParameter, "Summary")));
            Await(() => vm.IsPrSummarySubTab && vm.VisiblePrActivityComments.Count == 0,
                "Activity retirement cannot expose passive events on Summary");
            var offline = observer.ReadOfflinePullRequestList("pr-activity-review-fixture", checkout, "github.com/owner/reviews");
            Require(offline is { Count: 5 } && offline.All(row => row.Comments is null && row.ReviewVerdicts is null &&
                row.BodyReviewFindings is null && typeof(PullRequestDetail).GetProperty("ActivityReviews")?.GetValue(row) is null) &&
                Immutable() && reads == 1 && launches.Count == 0,
                "independent durable offline metadata only; no source mutation, external launch, action or refetch");
            Console.WriteLine("Native PR dismissed accepted: valid other events remain, dismissed omitted, invalid rosters refused, immutable offline and draft state.");

            bool Immutable() => vm.ActiveThread?.ThreadId == thread.ThreadId && observer.ReadComposerDraft(thread.ThreadId) == "Keep unsent draft." &&
                observer.ReadComposerDraft(peer.ThreadId) == "Keep peer draft." && observer.ReadComposerQueue().Count == 0 &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0;
            bool OwnedRows() => Mounted().SequenceEqual(vm.VisiblePrActivityComments, ReferenceEqualityComparer.Instance);
            Button ButtonMatching(Func<Button, bool> predicate) =>
                panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && predicate(button));
            void Activity()
            {
                Click(window, ButtonMatching(button => Equals(button.CommandParameter, "Activity")));
                Await(() => vm.IsPrActivitySubTab && panel.FindControl<ItemsControl>("PrActivityCommentRows") is { IsEffectivelyVisible: true },
                    "real selected PR Activity tab mounts");
            }
            void Oldest()
            {
                if (vm.IsPrActivityNewestFirst)
                    Click(window, ButtonMatching(button => button.Name == "PrActivitySortButton"));
                Await(() => !vm.IsPrActivityNewestFirst, "real Activity oldest sort selected");
            }
            void Open(int number)
            {
                Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
                Await(() => vm.SelectedPullRequest is null, "back restores current list");
                Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                    button.CommandParameter is PullRequestItemViewModel row && row.Number == number));
                Await(() => vm.SelectedPullRequest?.Number == number && vm.IsPrSummarySubTab, "exact selected row opens Summary");
            }
            PullRequestCommentItem[] Mounted() => panel.FindControl<ItemsControl>("PrActivityCommentRows")!
                .GetVisualDescendants().OfType<Border>()
                .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                    row.DataContext is PullRequestCommentItem && row.Child is StackPanel stack &&
                    stack.Children.OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text == ((PullRequestCommentItem)row.DataContext).Author))
                .Select(row => (PullRequestCommentItem)row.DataContext!).Distinct<PullRequestCommentItem>(ReferenceEqualityComparer.Instance).ToArray();
            bool VisibleText(string chinese, string english) => panel.FindControl<ItemsControl>("PrActivityCommentRows")!
                .GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    (text.Text == chinese || text.Text == english));
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        string Git(params string[] args)
        {
            // The headless fixture runs on Avalonia's UI synchronization
            // context, while the real process helper awaits async exit and pipes.
            // Start that same bounded local Git operation off the dispatcher.
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, budget.Token))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local fixture git metadata: " + string.Join(' ', args));
            return result.StdOut;
        }

        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
