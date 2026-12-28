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
    // Exact frozen pullRequestDetail.logic.test.ts:175 seven event IDs.
    internal static void NativePrActivityTimeline()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var oldRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var oldHost = Environment.GetEnvironmentVariable("GH_HOST");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Environment.SetEnvironmentVariable("GH_HOST", null);
        Git("init", "-q", "-b", "main");
        Git("remote", "add", "origin", "https://github.com/owner/timeline.git");
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:pr-activity-timeline-fixture", checkout);
        var thread = store.CreateThread("pr-activity-timeline-fixture", "Fixture", "Timeline", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Keep exact unsent timeline draft");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        const string valid = """
            {"number":11,"title":"Timeline fixture","state":"MERGED","url":"https://github.com/owner/timeline/pull/11",
             "createdAt":"2026-07-01T00:00:00Z","mergedAt":"2026-07-05T00:00:00Z","closedAt":null,
             "commits":[{"oid":"1baf7bdcafe","messageHeadline":"add the page","committedDate":"2026-07-02T00:00:00Z"}],
             "comments":[
              {"id":"new-comment-1","author":{"login":"bilal"},"body":"newest","createdAt":"2026-07-04T00:00:00Z"},
              {"id":"new-comment-2","author":{"login":"bilal"},"body":"newer","createdAt":"2026-07-03T00:00:00Z"},
              {"id":"old-comment-1","author":{"login":"bilal"},"body":"older","createdAt":"2026-07-01T12:00:00Z"},
              {"id":"old-comment-2","author":{"login":"bilal"},"body":"oldest","createdAt":"2026-07-01T06:00:00Z"}],
             "reviews":[]}
            """;
        var malformed = ReplaceNumber(valid, 22).Replace("2026-07-02T00:00:00Z", "2026-07-02", StringComparison.Ordinal);
        var duplicate = ReplaceNumber(valid, 33).Replace("old-comment-2", "old-comment-1", StringComparison.Ordinal);
        var missing = ReplaceNumber(valid, 44).Replace("\"closedAt\":null,", "", StringComparison.Ordinal);
        var withReview = ReplaceNumber(valid, 55).Replace("\"reviews\":[]",
            """
            "reviews":[{"id":"approved","author":{"login":"reviewer"},"body":"looks good","state":"APPROVED","submittedAt":"2026-07-03T12:00:00Z"}]
            """, StringComparison.Ordinal);
        var response = "[" + string.Join(',', new[] { valid, malformed, duplicate, missing, withReview }) + "]";
        var reads = 0;
        var requestedTimeline = false;
        TaskCompletionSource<(int, string, string)>? holdNext = null, held = null, oversized = null;
        var fake = new GitHubSourceControlService(new ProjectMachine(command: (directory, exe, args, input, env, token) =>
        {
            Require(directory == checkout, "timeline read exact bound checkout");
            if (exe == "git")
            {
                Require(args.SequenceEqual(["remote", "-v"]) || args.SequenceEqual(["rev-parse", "--show-toplevel"]) ||
                    args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp",
                    "only existing local repository metadata probes");
                return ProjectMachine.Local.RunAsync(directory, exe, args, token, input, env);
            }
            Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                args.Zip(args.Skip(1)).Any(pair => pair.First == "--repo" && pair.Second == "github.com/owner/timeline"),
                "only one existing opted-in exact local PR list route");
            var fields = args.Zip(args.Skip(1)).Single(pair => pair.First == "--json").Second.Split(',');
            Require(fields.Contains("reviews"), "existing review field retained");
            requestedTimeline = new[] { "createdAt", "mergedAt", "closedAt", "commits" }.All(fields.Contains);
            Interlocked.Increment(ref reads);
            if (Interlocked.Exchange(ref holdNext, null) is { } pending) return pending.Task;
            return Task.FromResult((0, response, ""));
        }));
        typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 800, Height = 950, Content = panel };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            window.Show(); window.Activate(); Pump(140);
            Click(window, FindButton(button => Equals(button.CommandParameter, "PR")));
            Await(() => vm.SelectedPullRequest is not null, "real mounted PR detail");
            if (vm.SelectedPullRequest?.Number != 11) Open(11);
            var selected = vm.SelectedPullRequest!;
            Require(selected.Comments.Select(comment => comment.Body).SequenceEqual(["newest", "newer", "older", "oldest"]),
                "ordinary Summary preserves exact four comments before Activity");
            Activity();
            var before = VisibleOrdinaryComments();
            Console.WriteLine("Native PR timeline preflight: real local selected PR, exact four existing Summary comments, same verified list read.");
            if (panel.FindControl<ItemsControl>("PrActivityTimelineRows") is null)
            {
                Require(before.Select(comment => comment.Body).SequenceEqual(["newest", "newer", "older", "oldest"]) &&
                    !requestedTimeline && reads == 1, "old real flat four-comment list has no typed event admission");
                Console.WriteLine("Native PR timeline red: flat Activity lacks creation, commit, merge and separated conversation sections.");
                Require(false, "Activity timeline sections missing");
            }

            string[] exact =
            [
                "event:merged",
                "comments:new-comment-1,new-comment-2",
                "event:1baf7bdcafe",
                "comments:old-comment-1,old-comment-2",
                "event:created"
            ];
            Await(() => Sections().SequenceEqual(exact), "five exact mounted newest timeline sections with seven IDs");
            Require(requestedTimeline && reads == 1 && before.Length == 0 &&
                panel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == "add the page") &&
                panel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == "1baf7bdcafe") &&
                MountedTimelineComments().SequenceEqual(selected.Comments, ReferenceEqualityComparer.Instance) &&
                panel.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Name == "PrActivityTimelineGroupHeading" &&
                    text.IsEffectivelyVisible) == 2,
                "typed markers are literal, four exact ordinary loaded comment refs, no duplicate flat rows, same read count");
            var newestScope = ReadingScope();
            var timelineSignature = ScopeSignature(newestScope);
            Require(timelineSignature is { Length: 64 } && ScopeNewest(newestScope),
                "typed newest timeline has its own bounded reading-position identity");
            Click(window, FindButton(button => button.Name == "PrActivitySortButton"));
            Await(() => Sections().SequenceEqual([
                "event:created", "comments:old-comment-2,old-comment-1", "event:1baf7bdcafe",
                "comments:new-comment-2,new-comment-1", "event:merged"]),
                "physical oldest sort reverses chronology and groups only contiguous comments");
            var oldestScope = ReadingScope();
            Require(!Equals(newestScope, oldestScope) && ScopeSignature(oldestScope) == timelineSignature && !ScopeNewest(oldestScope),
                "oldest and newest coordinates cannot share remembered position");
            Click(window, FindButton(button => button.Name == "PrActivitySortButton"));
            Await(() => Sections().SequenceEqual(exact) && Equals(ReadingScope(), newestScope),
                "physical newest restores exact five sections and reading-position key");
            Console.WriteLine("Native PR timeline vector: five mounted frozen groups, seven exact IDs, literal commit, real newest/oldest and exact comment identities.");

            foreach (var number in new[] { 22, 33, 44 })
            {
                Open(number); Activity();
                Await(() => Sections().Length == 0 && VisibleOrdinaryComments().Length == vm.SelectedPullRequest!.Comments.Count,
                    "malformed time, duplicate ID and missing required field each fall back to existing ordinary comments");
                Require(VisibleOrdinaryComments().Length > 0 &&
                    !panel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text == "add the page"), "no invented partial event markers");
            }
            Open(55); Activity();
            Await(() => Sections().SequenceEqual([
                "event:merged", "comments:new-comment-1", "event:approved", "comments:new-comment-2",
                "event:1baf7bdcafe", "comments:old-comment-1,old-comment-2", "event:created"]),
                "typed approval separates ordinary conversation sections, not hidden or duplicated");
            Require(MountedTimelineComments().Length == 5, "existing passive review text stays represented");
            Open(11); Activity();
            Await(() => Sections().SequenceEqual(exact), "old selected row restored exact current snapshot");
            held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref holdNext, held);
            typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
            Await(() => reads == 2 && Sections().Length == 0 && VisibleOrdinaryComments().Length == 4,
                "held same-checkout refresh immediately retires exact old transient timeline");
            Require(ScopeSignature(ReadingScope()) is null && !Equals(ReadingScope(), newestScope),
                "flat fallback cannot reuse typed timeline position while current read is pending");
            held.TrySetResult((0, response, ""));
            Await(() => Sections().SequenceEqual(exact) && !ReferenceEquals(vm.SelectedPullRequest, selected) &&
                Equals(ReadingScope(), newestScope),
                "current observed replacement alone restores events");
            Click(window, FindButton(button => Equals(button.CommandParameter, "Summary")));
            Await(() => Sections().Length == 0 && vm.IsPrSummarySubTab &&
                vm.SelectedPullRequest!.Comments.Count == 4, "leaving Activity retires event presentation only");
            using var cold = new SqliteOrchestrationEngine(db);
            var offline = cold.ReadOfflinePullRequestList("pr-activity-timeline-fixture", checkout, "github.com/owner/timeline");
            Require(offline is { Count: 5 } && offline.All(row => row.Comments is null &&
                typeof(PullRequestDetail).GetProperty("ActivityTimeline")?.GetValue(row) is null) &&
                cold.ReadComposerDraft(thread.ThreadId) == "Keep exact unsent timeline draft" &&
                cold.ReadComposerQueue().Count == 0 && reads == 2 && launches.Count == 0,
                "transient display only, no offline event cache or queue/draft/browser action");
            Console.WriteLine("Native PR timeline controls: invalid roster fallback, approval boundary, held refresh retirement, fresh exact restore, no persisted events or action.");
            Console.WriteLine("Native PR timeline reading scope: typed newest, oldest and flat fallback have distinct positions; fresh exact roster restores only its key.");

            oversized = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref holdNext, oversized);
            typeof(MainWindowViewModel).GetMethod("RefreshLiveInspector", hidden)!.Invoke(vm, null);
            Await(() => reads == 3, "explicit same-route local observation starts once");
            // An in-process synthetic stdout just over the strict byte budget;
            // no large physical file and no actual external request.
            oversized.TrySetResult((0, new string('x', 8 * 1024 * 1024 + 1), ""));
            Await(() => vm.SelectedPullRequest is null && vm.InspectorRecentPullRequests.Count == 0 &&
                vm.InspectorGitHubStatus is "GitHub 动态观察超出安全读取范围或编码无效。" or
                    "GitHub activity observation exceeds the safe read limit or has invalid encoding.",
                "over-limit local stdout fails closed as one read without presenting raw payload");
            Pump(120);
            Require(reads == 3 && Sections().Length == 0 && launches.Count == 0 &&
                cold.ReadComposerDraft(thread.ThreadId) == "Keep exact unsent timeline draft" &&
                cold.ReadComposerQueue().Count == 0, "no retry, provider or draft action on bounded read refusal");
            Console.WriteLine("Native PR timeline limit: one oversized synthetic stdout fails closed before parsing without another request.");
            // A different verified-local repository between route discovery
            // and the before-observation must not request the new fields at
            // all. Exercise the same production method with exact inert
            // local metadata/CLI responses, off the UI synchronization context.
            var routeReads = 0;
            var mismatchReads = 0;
            var mismatch = new GitHubSourceControlService(new ProjectMachine(command: (directory, exe, args, input, env, token) =>
            {
                Require(directory == checkout, "pre-read mismatch exact own synthetic local checkout");
                if (exe == "git")
                {
                    if (args.SequenceEqual(["rev-parse", "--show-toplevel"])) return Task.FromResult((0, checkout + "\n", ""));
                    if (args.SequenceEqual(["remote", "-v"]))
                    {
                        var repoName = Interlocked.Increment(ref routeReads) == 1 ? "timeline" : "replacement";
                        return Task.FromResult((0, $"origin\thttps://github.com/owner/{repoName}.git (fetch)\n", ""));
                    }
                    Require(args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp",
                        "only ordinary local git metadata reads in mismatch fixture");
                    return Task.FromResult((1, "", ""));
                }
                var fields = args.Zip(args.Skip(1)).Single(pair => pair.First == "--json").Second.Split(',');
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.Zip(args.Skip(1)).Any(pair => pair.First == "--repo" && pair.Second == "github.com/owner/timeline") &&
                    fields.Contains("reviews") && !fields.Any(field => field is "createdAt" or "mergedAt" or "closedAt" or "commits"),
                    "pre-read repository mismatch retains the ordinary list arguments without any expanded timeline field");
                Interlocked.Increment(ref mismatchReads);
                return Task.FromResult((0, response, ""));
            }));
            // Reflection keeps the exact same test source compilable on the
            // old release, where this optional timeline argument is absent.
            var readMethod = typeof(GitHubSourceControlService).GetMethod("GetRecentPullRequestSnapshotAsync")!;
            var mismatchResult = Task.Run(() =>
                (Task<(IReadOnlyList<PullRequestDetail> Items, string? Error, string? VerifiedRepository)>)
                    readMethod.Invoke(mismatch, [checkout, CancellationToken.None, false, true, true, true])!)
                .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Require(routeReads == 2 && mismatchReads == 1 && mismatchResult.Error is null &&
                mismatchResult.VerifiedRepository == "github.com/owner/timeline" && mismatchResult.Items.Count == 5 &&
                mismatchResult.Items[0].Comments is { Count: 4 } &&
                mismatchResult.Items.All(row => typeof(PullRequestDetail).GetProperty("ActivityTimeline")?.GetValue(row) is null),
                "mismatch reads ordinary metadata once, never obtains or publishes new timeline evidence");
            Console.WriteLine("Native PR timeline route: selected repository differs from before-local observation; ordinary fields only, one inert read, no typed timeline.");
            Console.WriteLine("Native PR timeline accepted: exact frozen native event and contiguous conversation chronology through actual mounted Activity.");
        }
        finally
        {
            held?.TrySetResult((1, "", "fixture closed"));
            oversized?.TrySetResult((1, "", "fixture closed"));
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Environment.SetEnvironmentVariable("GH_REPO", oldRepo);
            Environment.SetEnvironmentVariable("GH_HOST", oldHost);
        }

        object? ReadingScope() => typeof(MainWindowViewModel).GetProperty("CurrentPullRequestReadingScope", hidden)!.GetValue(vm);
        static string? ScopeSignature(object? scope) => (string?)scope?.GetType().GetProperty("ActivityTimelineSignature")?.GetValue(scope);
        static bool ScopeNewest(object? scope) => Equals(scope?.GetType().GetProperty("ActivityNewestFirst")?.GetValue(scope), true);

        static string ReplaceNumber(string text, int number) => text.Replace("\"number\":11", $"\"number\":{number}", StringComparison.Ordinal)
            .Replace("/pull/11", $"/pull/{number}", StringComparison.Ordinal);
        Button FindButton(Func<Button, bool> predicate) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && predicate(button));
        void Activity()
        {
            if (!vm.IsPrActivitySubTab) Click(window, FindButton(button => Equals(button.CommandParameter, "Activity")));
            Await(() => vm.IsPrActivitySubTab, "actual Activity tab selected");
            Pump(60);
        }
        void Open(int number)
        {
            if (vm.SelectedPullRequest is not null)
                Click(window, FindButton(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
            Await(() => vm.SelectedPullRequest is null, "native PR list restored");
            Click(window, FindButton(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                button.CommandParameter is PullRequestItemViewModel row && row.Number == number));
            Await(() => vm.SelectedPullRequest?.Number == number && vm.IsPrSummarySubTab, "exact mounted PR row opens Summary");
        }
        PullRequestCommentItem[] VisibleOrdinaryComments() => panel.FindControl<ItemsControl>("PrActivityCommentRows")!
            .GetVisualDescendants().OfType<Border>().Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                row.DataContext is PullRequestCommentItem && row.Child is StackPanel)
            .Select(row => (PullRequestCommentItem)row.DataContext!).Distinct<PullRequestCommentItem>(ReferenceEqualityComparer.Instance).ToArray();
        string[] Sections()
        {
            if (panel.FindControl<ItemsControl>("PrActivityTimelineRows") is not { IsEffectivelyVisible: true } rows) return [];
            return rows.GetVisualDescendants().OfType<StackPanel>().Where(section => section.Name == "PrActivityTimelineSection" &&
                section.IsEffectivelyVisible && section.Bounds.Height > 0 && section.DataContext is not null)
                .Select(section =>
                {
                    var context = section.DataContext!;
                    var grouped = (bool)context.GetType().GetProperty("IsCommentGroup")!.GetValue(context)!;
                    var ids = section.GetVisualDescendants().OfType<StackPanel>()
                        .Where(row => row.Name == "PrActivityTimelineEvent" && row.IsEffectivelyVisible &&
                            row.Bounds.Height > 0 && row.DataContext is not null).Select(row =>
                                (string)row.DataContext!.GetType().GetProperty("Id")!.GetValue(row.DataContext)!).ToArray();
                    return (grouped ? "comments:" : "event:") + string.Join(',', ids);
                }).ToArray();
        }
        PullRequestCommentItem[] MountedTimelineComments() => panel.FindControl<ItemsControl>("PrActivityTimelineRows")!
            .GetVisualDescendants().OfType<Border>().Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                row.DataContext is PullRequestCommentItem && row.Child is StackPanel)
            .Select(row => (PullRequestCommentItem)row.DataContext!).Distinct<PullRequestCommentItem>(ReferenceEqualityComparer.Instance).ToArray();
        void Git(params string[] args)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(checkout, "git", args, budget.Token))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local inert timeline fixture git: " + string.Join(' ', args));
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
