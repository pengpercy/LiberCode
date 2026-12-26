using System.Collections.Specialized;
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
    // Frozen gitHubPullRequestJson.test.ts:629 / :635. Existing one verified
    // PR list observation, no additional provider fields or operations.
    internal static void NativePrActivityReviewEvents(bool repositoryScopeOnly = false)
    {
        var priorRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var priorHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            RunNativePrActivityReviewEvents(repositoryScopeOnly);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", priorRepo);
            Environment.SetEnvironmentVariable("GH_HOST", priorHost);
        }
    }

    private static void RunNativePrActivityReviewEvents(bool repositoryScopeOnly)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        const string originalOrigin = "https://github.com/owner/reviews.git";
        const string replacementOrigin = "https://github.com/owner/replacement.git";
        Git("init", "-q", "-b", "main");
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
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var reads = 0;
        TaskCompletionSource<(int, string, string)>? holdNext = null;
        TaskCompletionSource<(int, string, string)>? oldHeld = null, peerHeld = null;
        TaskCompletionSource<(int, string, string)>? reentryHeld = null, reentryPeerHeld = null;
        var response = "";
        var observedRoute = "";
        TaskCompletionSource<(int, string, string)>? repositoryHeld = null;
        var fake = new GitHubSourceControlService(new ProjectMachine(command: (directory, exe, args, input, env, token) =>
        {
            Require(directory == checkout, "PR review events read only the exact bound checkout");
            if (exe == "git")
            {
                Require(args.SequenceEqual(["remote", "-v"]) || args.SequenceEqual(["rev-parse", "--show-toplevel"]) ||
                    args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp",
                    "only existing local repository metadata probes are allowed");
                return ProjectMachine.Local.RunAsync(directory, exe, args, token, input, env);
            }
            var route = args.Zip(args.Skip(1)).Single(pair => pair.First == "--repo").Second;
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                (route == "github.com/owner/reviews" || repositoryScopeOnly && route == "github.com/owner/replacement") &&
                args.Any(arg => arg.Split(',').Contains("reviews")),
                "only the existing verified opted-in PR list can supply review display events");
            observedRoute = route;
            Interlocked.Increment(ref reads);
            if (Interlocked.Exchange(ref holdNext, null) is { } held) return held.Task;
            // No upper-level PR author; avoid the unrelated avatar route.
            response = """
                [
                  {"number":11,"title":"First fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/11",
                   "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
                   "reviews":[
                     {"id":"r2","author":{"login":"approval-reviewer"},"body":"   ","state":"APPROVED","submittedAt":"2026-07-06T00:00:00Z"},
                     {"id":"r1","author":{"login":"change-reviewer"},"body":"first","state":"CHANGES_REQUESTED","submittedAt":"2026-07-03T00:00:00Z"}]},
                  {"number":22,"title":"Second fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/22",
                   "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
                   "reviews":[
                     {"id":"r4","author":{"login":"empty-review"},"body":"","state":"COMMENTED","submittedAt":"2026-07-07T00:00:00Z"},
                     {"id":"r5","author":{"login":"text-review"},"body":"Looks good.","state":"COMMENTED","submittedAt":"2026-07-08T00:00:00Z"},
                     {"id":"r6","author":{"login":"literal-review"},"body":"[literal](https://example.invalid)","state":"COMMENTED","submittedAt":"2026-07-09T00:00:00Z"}]},
                  {"number":33,"title":"Duplicate fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/33",
                   "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
                   "reviews":[
                     {"id":"same","author":{"login":"duplicate-review"},"body":"duplicate","state":"APPROVED","submittedAt":"2026-07-03T00:00:00Z"},
                     {"id":"same","author":{"login":"duplicate-review"},"body":"duplicate","state":"COMMENTED","submittedAt":"2026-07-05T00:00:00Z"}]},
                  {"number":44,"title":"Malformed fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/44",
                   "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
                   "reviews":[{"id":"r1","author":{"login":"invalid-review"},"body":"invalid","state":"APPROVED","submittedAt":"2026-07-03"}]},
                  {"number":55,"title":"Missing identity fixture","state":"OPEN","url":"https://github.com/owner/reviews/pull/55",
                   "comments":[{"id":"c1","author":{"login":"issue-comment"},"body":"second","createdAt":"2026-07-04T00:00:00Z"}],
                   "reviews":[{"author":{"login":"missing-review"},"body":"missing","state":"APPROVED","submittedAt":"2026-07-03T00:00:00Z"}]}
                ]
                """;
            if (route == "github.com/owner/replacement")
                response = response.Replace("github.com/owner/reviews/", "github.com/owner/replacement/", StringComparison.Ordinal)
                    .Replace("\"state\":\"OPEN\"", "\"state\":\"CLOSED\"", StringComparison.Ordinal)
                    .Replace("\"body\":\"first\"", "\"body\":\"fresh replacement review\"", StringComparison.Ordinal);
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
            Await(() => vm.SelectedPullRequest?.Number == 11, "actual verified native PR 11 opens");
            var first = vm.SelectedPullRequest!;
            Require(first.Comments is [{ Body: "second", Author: "issue-comment" }] &&
                first.Model.ReviewVerdicts is { Count: 2 } && first.Model.BodyReviewFindings is { Count: 1 },
                "existing exact ordinary comments, review verdicts and draft evidence preflight");
            Activity();
            Oldest();
            Await(() => Mounted().Any(row => row.Body == "second"), "ordinary exact comment body mounts in actual Activity");
            Require(vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.IsPrActivitySubTab &&
                ReferenceEquals(vm.SelectedPullRequest, first) && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                Mounted().Count(row => row.Body == "second") == 1 && reads == 1 && launches.Count == 0,
                "exact owned visible selected PR Activity and one already-opted-in verified read");
            Console.WriteLine("native PR activity reviews preflight: exact selected mounted PR, ordinary comment, existing verdict and body evidence, one bound read");
            Require(Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]),
                "native PR activity reviews red: chronological review/comment/review with bodyless approval must be mounted");
            Require(VisibleText("已批准", "Approved") && VisibleText("要求修改", "Changes requested") &&
                vm.VisiblePrActivityComments.Select(row => row.Author).SequenceEqual(
                    ["change-reviewer", "issue-comment", "approval-reviewer"]),
                "bodyless approval and change request display their own inert state labels and exact chronology");
            Require(first.Comments is [{ Body: "second" }] && first.Model.ReviewVerdicts is { Count: 2 } &&
                first.Model.BodyReviewFindings is { Count: 1 }, "review display does not change ordinary comments or action evidence");

            if (repositoryScopeOnly)
            {
                var originalResponse = response;
                repositoryHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Interlocked.Exchange(ref holdNext, repositoryHeld);
                typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
                Await(() => reads == 2 && observedRoute == "github.com/owner/reviews" &&
                    ReferenceEquals(vm.SelectedPullRequest, first), "exact old-repo request held after local before observation");
                Git("remote", "set-url", "origin", replacementOrigin);
                Require(Git("remote", "get-url", "origin").Trim() == replacementOrigin &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "actual fetch origin changed while exact same path and conversation remain current");
                Console.WriteLine("native PR Activity repository preflight: actual initial review, held old-repo read and changed real local origin");
                repositoryHeld.TrySetResult((0, originalResponse, ""));
                Await(() => vm.SelectedPullRequest?.Number == 11 && !ReferenceEquals(vm.SelectedPullRequest, first) &&
                    Mounted().Any(row => row.Body == "second"), "ordinary old-repo card retains existing accepted response behavior");
                Require(vm.SelectedPullRequest!.Comments is [{ Body: "second" }] &&
                    vm.SelectedPullRequest.Model.ReviewVerdicts is { Count: 2 } &&
                    vm.SelectedPullRequest.Model.BodyReviewFindings is { Count: 1 },
                    "ordinary comment, review verdict and draft evidence contracts unchanged");
                if (Mounted().Any(row => row.Body == "first" || row.IsActivityApproval))
                    Console.WriteLine("native PR Activity repository old outcome: held old-origin review events remain visible after actual origin changed");
                Require(Mounted().Select(row => row.Body).SequenceEqual(["second"]) &&
                    !VisibleText("已批准", "Approved") && !VisibleText("要求修改", "Changes requested"),
                    "native PR Activity repository red: old-origin transient reviews must not mount after local repository changes during the read");

                typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
                Await(() => reads == 3 && observedRoute == "github.com/owner/replacement" &&
                    vm.InspectorRecentPullRequests.Any(row => row.Url == "https://github.com/owner/replacement/pull/11"),
                    "new exact local repository response supplies fresh closed PR");
                if (vm.SelectedPullRequest is null)
                {
                    Click(window, ButtonMatching(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                        button.CommandParameter is PullRequestItemViewModel row && row.Number == 11));
                    Await(() => vm.SelectedPullRequest?.Number == 11, "fresh exact selected row opens");
                }
                if (!vm.IsPrActivitySubTab) Activity();
                Oldest();
                Await(() => vm.SelectedPullRequest?.Url == "https://github.com/owner/replacement/pull/11" && vm.SelectedPullRequest.Model.State == "CLOSED" &&
                    Mounted().Select(row => row.Body).SequenceEqual(["fresh replacement review", "second", ""]),
                    "fresh exact before/after repository admits review events on a closed PR");
                var fresh = vm.SelectedPullRequest!;
                var replacementResponse = response;
                repositoryHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Interlocked.Exchange(ref holdNext, repositoryHeld);
                typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
                Await(() => reads == 4 && observedRoute == "github.com/owner/replacement" &&
                    ReferenceEquals(vm.SelectedPullRequest, fresh), "held replacement request owns fresh owner");
                Git("remote", "remove", "origin");
                repositoryHeld.TrySetResult((0, replacementResponse, ""));
                Await(() => vm.SelectedPullRequest?.Number == 11 && !ReferenceEquals(vm.SelectedPullRequest, fresh) &&
                    Mounted().Any(row => row.Body == "second"), "ordinary replacement card remains on existing passive list");
                Require(Mounted().Select(row => row.Body).SequenceEqual(["second"]) &&
                    !VisibleText("已批准", "Approved") && !VisibleText("要求修改", "Changes requested") &&
                    vm.SelectedPullRequest!.Model.ReviewVerdicts is { Count: 2 } &&
                    store.ReadComposerDraft(thread.ThreadId) == "Keep unsent draft." && reads == 4 && launches.Count == 0,
                    "unavailable actual after-observation refuses transient reviews, keeps ordinary evidence and draft, no extra hosting requests");
                Console.WriteLine("native PR Activity repository accepted: changed and unavailable local after-observation refuse old transient reviews; fresh closed PR exact and ordinary evidence retained");
                return;
            }

            Click(window, ButtonMatching(button => button.Name == "PrActivitySortButton"));
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["", "second", "first"]),
                "actual independent Activity sort reverses exact mixed chronology");
            // Hold a newer same-checkout observation while the original
            // selected card remains mounted. Its transient events must retire
            // immediately, not only when the asynchronous reply arrives.
            oldHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref holdNext, oldHeld);
            typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
            Await(() => reads == 2 && ReferenceEquals(vm.SelectedPullRequest, first),
                "the actual same-checkout refresh is held, original PR remains mounted");
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["second"]) &&
                vm.VisiblePrActivityComments is [{ Body: "second" }],
                "request epoch synchronously retires stale visible transient reviews while the ordinary card remains");
            Require(!VisibleText("已批准", "Approved") && !VisibleText("要求修改", "Changes requested"),
                "no retired review state label remains mounted during the held read");

            peerHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref holdNext, peerHeld);
            vm.SelectThreadCommand.Execute(peer);
            Await(() => vm.ActiveThread?.ThreadId == peer.ThreadId && reads == 3,
                "real same-project peer conversation switches and its new list read is also held");
            Require(!vm.VisiblePrActivityComments.Any(row => row.Body == "first"),
                "current peer cannot display the retired previous conversation review observation");
            oldHeld.TrySetResult((0, response.Replace("\"body\":\"first\"", "\"body\":\"stale review\"", StringComparison.Ordinal), ""));
            Pump(180);
            Require(vm.ActiveThread?.ThreadId == peer.ThreadId &&
                !vm.VisiblePrActivityComments.Any(row => row.Body is "first" or "stale review"),
                "older held response cannot publish into the current pending peer visit");
            peerHeld.TrySetResult((0, response, ""));
            Await(() => vm.SelectedPullRequest?.Number == 11 && !ReferenceEquals(vm.SelectedPullRequest, first),
                "only the newer peer-owned exact observation installs");
            if (!vm.IsPrActivitySubTab) Activity();
            Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]),
                "fresh current-peer approval and review chronology is visible");
            vm.SelectThreadCommand.Execute(thread);
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId && reads == 4 &&
                vm.SelectedPullRequest?.Number == 11, "return to original conversation obtains its own new observation");
            if (!vm.IsPrActivitySubTab) Activity();
            Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]),
                "original conversation now owns its distinct latest review observation");
            // A successful response may still retire synchronously DURING
            // publication: the observable PR-list Reset can cause actual
            // navigation to the same-checkout peer before any new row is bound.
            // Unlike the held-old-reply case above, this response already
            // passed the dispatcher's first request check.
            var beforeReentry = vm.SelectedPullRequest;
            reentryHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
            reentryPeerHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref holdNext, reentryHeld);
            typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
            Await(() => reads == 5 && ReferenceEquals(vm.SelectedPullRequest, beforeReentry),
                "the new same-checkout response is held before actual publication");
            var entered = false;
            var switchedInsideReset = false;
            NotifyCollectionChangedEventHandler reenter = (_, change) =>
            {
                if (entered || change.Action != NotifyCollectionChangedAction.Reset) return;
                entered = true;
                Interlocked.Exchange(ref holdNext, reentryPeerHeld);
                vm.SelectThreadCommand.Execute(peer);
                switchedInsideReset = vm.ActiveThread?.ThreadId == peer.ThreadId;
            };
            vm.InspectorRecentPullRequests.CollectionChanged += reenter;
            try
            {
                reentryHeld.TrySetResult((0, response.Replace("\"body\":\"first\"", "\"body\":\"reentrant retired review\"", StringComparison.Ordinal), ""));
                Await(() => entered && switchedInsideReset && reads == 6 && vm.ActiveThread?.ThreadId == peer.ThreadId,
                    "the actual list Reset synchronously selects the same-project peer while its new read is held");
            }
            finally { vm.InspectorRecentPullRequests.CollectionChanged -= reenter; }
            Pump(120);
            if (!vm.IsPrActivitySubTab) Activity();
            Oldest();
            Await(() => vm.SelectedPullRequest?.Number == 11 && Mounted().Any(row => row.Body == "second"),
                "the ordinary selected card remains mounted during the reentrant peer read");
            Require(Mounted().Select(row => row.Body).SequenceEqual(["second"]) &&
                vm.VisiblePrActivityComments is [{ Body: "second" }] &&
                !VisibleText("已批准", "Approved") && !VisibleText("要求修改", "Changes requested"),
                "accepted but reentrantly retired PR-list response never mints a transient review receipt for the new peer");
            var retiredCard = vm.SelectedPullRequest;
            reentryPeerHeld.TrySetResult((0, response, ""));
            Await(() => vm.SelectedPullRequest?.Number == 11 && !ReferenceEquals(vm.SelectedPullRequest, retiredCard),
                "the actual newly owned peer observation replaces the retired list");
            if (!vm.IsPrActivitySubTab) Activity();
            Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]),
                "fresh exact peer review receipt appears only after the new accepted response");
            Console.WriteLine("native PR activity reentry accepted: collection Reset selects peer before old rows bind; fresh request alone owns live reviews");

            Open(22);
            Activity(); Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(
                ["second", "Looks good.", "[literal](https://example.invalid)"]),
                "empty COMMENTED review is absent; nonempty COMMENTED and original comment stay in order");
            Require(!Mounted().Any(row => row.Author == "empty-review") &&
                panel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == "[literal](https://example.invalid)") &&
                !panel.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                    body.IsEffectivelyVisible && body.SourceText.Contains("example.invalid", StringComparison.Ordinal)),
                "review body stays literal and does not acquire the ordinary Markdown link route");
            foreach (var number in new[] { 33, 44, 55 })
            {
                Open(number); Activity(); Oldest();
                Await(() => Mounted().Select(row => row.Body).SequenceEqual(["second"]),
                    "ambiguous or invalid review roster contributes no display events");
            }
            Open(11); Activity(); Oldest();
            Await(() => Mounted().Select(row => row.Body).SequenceEqual(["first", "second", ""]),
                "returning to the exact owned PR restores only its own live observation");
            Click(window, ButtonMatching(button => Equals(button.CommandParameter, "Summary")));
            Await(() => vm.IsPrSummarySubTab && vm.VisiblePrActivityComments.Count == 0,
                "leaving Activity retires all transient mounted events");
            Require(vm.SelectedPullRequest!.Comments is [{ Body: "second" }] && reads == 6 && launches.Count == 0 &&
                store.ReadComposerDraft(thread.ThreadId) == "Keep unsent draft." &&
                store.ReadComposerDraft(peer.ThreadId) == "Keep peer draft.",
                "no extra read, browser action, comment or local draft mutation");
            using var cold = new SqliteOrchestrationEngine(db);
            var offline = cold.ReadOfflinePullRequestList("pr-activity-review-fixture", checkout, "github.com/owner/reviews");
            Require(offline is { Count: 5 } && offline.All(row => row.Comments is null && row.ReviewVerdicts is null &&
                row.BodyReviewFindings is null && typeof(PullRequestDetail).GetProperty("ActivityReviews")?.GetValue(row) is null), "independent SQLite offline list retains metadata only");
            Console.WriteLine("native PR activity reviews accepted: exact live chronological approval and comments, invalid roster refusals, literal text, no action or persisted detail");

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
            repositoryHeld?.TrySetResult((1, "", "fixture closed"));
            oldHeld?.TrySetResult((1, "", "fixture closed"));
            peerHeld?.TrySetResult((1, "", "fixture closed"));
            reentryHeld?.TrySetResult((1, "", "fixture closed"));
            reentryPeerHeld?.TrySetResult((1, "", "fixture closed"));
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
