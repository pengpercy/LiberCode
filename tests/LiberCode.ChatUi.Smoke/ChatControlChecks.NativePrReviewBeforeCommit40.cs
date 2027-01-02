using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen mobile pullRequestStatus.test.ts:40: dismissed approval is absent;
    // a decisive 09:00 approval precedes a 10:00 loaded commit. Native display
    // only, not global review/merge eligibility, remote history completeness,
    // or a provider observation. The frozen test's 6-character OID is replaced
    // by a valid synthetic 7-character native commit ID; dates remain exact.
    internal static void NativePrReviewBeforeCommit40()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                .All(key => Environment.GetEnvironmentVariable(key) is null),
            "isolated static native PR fixture; no credentials or outbound Git");
        const string repo = "fixture/pr-review40";
        const string draft = "Keep this independent unsent synthetic draft.";
        const string before = "julius · Approved";
        const string after = "julius · Approved (before an observed commit)";
        const string changed = "julius · Changes requested";
        var home = new Uri("https://github.com/" + repo + "/");
        var earlier = DateTimeOffset.Parse("2026-10-10T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var later = DateTimeOffset.Parse("2026-10-10T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var updated = later.AddMinutes(5);
        var opened = earlier.AddHours(-1);
        var commit = Commit(later);
        var approval = Review("r-approved", "julius", "APPROVED", earlier);

        // The native literal parser sees and resolves exact review inputs.
        // Typed timeline rows are synthetic already-loaded read-only evidence,
        // because the private observation parser is not a public test seam and
        // its service route is deliberately not exercised here.
        const string rawApproval = """
            {"id":"r-approved","author":{"login":"julius"},"state":"APPROVED","submittedAt":"2026-10-10T09:00:00Z","body":""}
            """;
        const string rawDismissed = """
            {"id":"r-dismissed","author":{"login":"julius"},"state":"DISMISSED","submittedAt":"2026-10-10T10:00:00Z","body":""}
            """;
        const string rawChanges = """
            {"id":"r-changes","author":{"login":"julius"},"state":"CHANGES_REQUESTED","submittedAt":"2026-10-10T09:00:00Z","body":""}
            """;

        var target = Model(41, "Frozen before loaded commit", rawApproval, Timeline(approval, commit));
        var dismissed = Model(42, "Dismissed frozen control", rawApproval + "," + rawDismissed, Timeline(commit));
        var same = Model(43, "Same time commit", rawApproval, Timeline(approval, Commit(earlier)));
        var older = Model(44, "Earlier commit", rawApproval, Timeline(approval, Commit(opened.AddMinutes(20))));
        var missing = Model(45, "No loaded timeline", rawApproval, null);
        var noCommit = Model(46, "No observed commit", rawApproval, Timeline(approval));
        var wrongReviewer = Model(47, "Different observed reviewer", rawApproval,
            Timeline(Review("r-approved", "other", "APPROVED", earlier), commit));
        var differentDate = Model(48, "Different approval timestamp", rawApproval,
            Timeline(Review("r-approved", "julius", "APPROVED", earlier.AddMinutes(1)), commit));
        var ambiguous = Model(49, "Duplicate matching approval", rawApproval,
            Timeline(approval, Review("r-other", "julius", "APPROVED", earlier), commit));
        var conflict = Model(50, "Same time conflicting verdict", rawApproval,
            Timeline(approval, Review("r-conflict", "julius", "CHANGES_REQUESTED", earlier), commit));
        var noRoute = Model(51, "No admitted repository receipt", rawApproval, Timeline(approval, commit))
            with { IssueReferenceRepository = null };
        var wrongRoute = Model(52, "Mismatched repository receipt", rawApproval, Timeline(approval, commit))
            with { IssueReferenceRepository = new Uri("https://github.com/fixture/other/") };
        var closed = Model(53, "Closed PR", rawApproval, Timeline(approval, commit))
            with { State = "CLOSED", HasObservedOpenState = false };
        var unobserved = Model(54, "No explicit open observation", rawApproval, Timeline(approval, commit))
            with { HasObservedOpenState = false };
        var changedRow = Model(55, "Change request remains decisive", rawChanges,
            Timeline(Review("r-changes", "julius", "CHANGES_REQUESTED", earlier), commit));
        var invalidDate = Model(56, "Malformed synthetic date receipt", rawApproval,
            Timeline(approval, new PullRequestActivityEvent("abc1234", "commit", default, "Update")));
        var invalidShape = Model(57, "Unknown activity kind", rawApproval,
            Timeline(approval, commit, new PullRequestActivityEvent("unknown", "unknown", later, "")));

        var missingUpdated = Model(58, "No observed update bound", rawApproval, Timeline(approval, commit))
            with { UpdatedAt = null };
        var earlierUpdated = Model(59, "Commit exceeds observed update bound", rawApproval, Timeline(approval, commit))
            with { UpdatedAt = earlier.AddMinutes(30) };

        var controlModels = new[]
        {
            dismissed, same, older, missing, noCommit, wrongReviewer, differentDate,
            ambiguous, conflict, noRoute, wrongRoute, closed, unobserved, changedRow,
            invalidDate, invalidShape, missingUpdated, earlierUpdated
        };
        var models = new[] { target }.Concat(controlModels).ToArray();
        Require(target.ReviewVerdicts is [{ Reviewer: "julius", Approved: true } verdict] &&
            verdict.SubmittedAt == earlier && target.Reviewers!.SequenceEqual(["julius"]) &&
            dismissed.ReviewVerdicts is { Count: 0 } &&
            changedRow.ReviewVerdicts is [{ Reviewer: "julius", Approved: false }] &&
            target.ActivityTimeline is [{ Kind: "commit", Id: "abc1234" } laterEvent,
                { Kind: "review" } earlierEvent, { Kind: "opened", Id: "created" }] &&
            laterEvent.At == later && target.UpdatedAt == updated && ReferenceEquals(earlierEvent, approval) &&
            approval.Comment is { Author: "julius", ActivityReviewState: "APPROVED", CreatedAt: { } actualAt } &&
            actualAt == earlier && models.All(row => row.Author.Length == 0 && row.Repository == repo),
            "exact frozen decisive approval and dismissal reach existing native literal parser; explicit synthetic event/commit times match; no author avatar");
        var rawVerdicts = models.Select(row => row.ReviewVerdicts).ToArray();
        var rawValue = rawVerdicts.Select(items => items!.ToArray()).ToArray();
        var timelines = models.Select(row => row.ActivityTimeline).ToArray();
        var eventValues = timelines.Select(items => items?.ToArray()).ToArray();
        var reviewers = models.Select(row => row.Reviewers!.ToArray()).ToArray();
        var originalRank = PullRequestListProjection.Rank(models).ToArray();
        var originalPassing = models.Select(PullRequestListProjection.MatchesPassingOrUnknownChecks).ToArray();

        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("pr-review-before-commit40", "Fixture", "Read-only synthetic PRs", Selection);
        var events = engine.GetEvents(thread.ThreadId).ToArray();
        var priorLanguage = UiText.LanguagePreference;
        var vm = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            ActiveRightPanelTab = "PR",
            IsRightPanelOpen = true,
            PullRequestQuery = "",
            OnlyPassingOrUnknownChecks = false
        };
        vm.Settings.StopProviderBackgroundRefresh();
        UiText.SetLanguage("English");
        vm.ComposerText = draft;
        Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0,
            "static ordinary in-memory fixture disables background PR/provider calls");
        var loaded = models.Select(model => new PullRequestItemViewModel(model)).ToArray();
        foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 1080, Height = 1050, Content = panel };
        var launches = 0;
        ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.IsPullRequestListVisible &&
                loaded.Length == 19 && loaded.All(row => RowButton(row) is not null),
                "actual native passive list mounts all nineteen exact source rows");
            Require(Immutable(), "synthetic parser results and conversation owner unchanged");
            for (var i = 1; i < loaded.Length; i++)
            {
                Select(loaded[i]);
                var expected = ReferenceEquals(loaded[i].Model, dismissed) ? Array.Empty<string>() :
                    new[] { ReferenceEquals(loaded[i].Model, changedRow) ? changed : before };
                Require(Measure(loaded[i]).SequenceEqual(expected) && Immutable(),
                    "actual conservative native control retains historical verdict or omission: " + loaded[i].Title);
            }
            Console.WriteLine("Native PR review before commit 40 controls: dismissed, same/older/no commit, missing timeline, mismatched/ambiguous approval, wrong scope/open state, decisive change request, malformed date, unknown event and missing/earlier update bound keep original visible verdicts or omission.");

            Select(loaded[0]);
            var labels = Measure(loaded[0]);
            Require(vm.SelectedPullRequest == loaded[0] && vm.IsPrSummarySubTab &&
                target.ReviewVerdicts is [{ Approved: true }] && target.Reviewers!.SequenceEqual(["julius"]) &&
                target.ActivityTimeline!.First().At == later && target.UpdatedAt == updated && Immutable(),
                "actual target mounted Summary corresponds to exact unchanged 09:00 approved reviewer and 10:00 loaded commit");
            Console.WriteLine("Native PR review before commit 40 preflight: exact frozen reviewer and two timestamps, valid 7-character synthetic commit ID, exact 10:05 update bound, actual current native Summary and unchanged raw approval/draft/rank.");
            Console.WriteLine("Native PR review before commit 40 measured: " + string.Join(" | ", labels));
            if (labels.SequenceEqual([before]))
                Console.WriteLine("Native PR review before commit 40 old outcome: the mounted 09:00 approval is shown without acknowledging the already-loaded 10:00 commit.");
            Require(labels.SequenceEqual([after]),
                "native PR review before commit 40 regression: exact mounted approval must indicate that a strictly newer commit is already observed");
            Select(loaded[1]);
            Require(Measure(loaded[1]).Length == 0 && Immutable(), "dismissed peer retires target label");
            Select(loaded[0]);
            Require(Measure(loaded[0]).SequenceEqual([after]) && Immutable(),
                "original exact observed temporal label remounts after unrelated peer");
            Console.WriteLine("Native PR review before commit 40 accepted: actual passive Summary qualifies only exact approved reviewer before an observed newer commit; raw verdict, peer controls, checks/ranking and independent draft unchanged.");

            bool Immutable() => vm.IsStaticPreview && vm.Providers.Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                engine.GetEvents(thread.ThreadId).SequenceEqual(events) &&
                engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                Volatile.Read(ref launches) == 0 && vm.InspectorRecentPullRequests.SequenceEqual(loaded) &&
                PullRequestListProjection.Rank(models).SequenceEqual(originalRank) &&
                models.Select(PullRequestListProjection.MatchesPassingOrUnknownChecks).SequenceEqual(originalPassing) &&
                loaded.Select((row, i) => ReferenceEquals(row.Model, models[i]) &&
                    ReferenceEquals(row.Model.ReviewVerdicts, rawVerdicts[i]) &&
                    row.Model.ReviewVerdicts!.SequenceEqual(rawValue[i]) &&
                    ReferenceEquals(row.Model.ActivityTimeline, timelines[i]) &&
                    (row.Model.ActivityTimeline is null || row.Model.ActivityTimeline.Zip(eventValues[i]!)
                        .All(pair => ReferenceEquals(pair.First, pair.Second))) &&
                    row.Model.Reviewers!.SequenceEqual(reviewers[i]) &&
                    row.ReviewDraftSource is null).All(value => value);

            Button? RowButton(PullRequestItemViewModel row) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                ReferenceEquals(b.CommandParameter, row));

            void Select(PullRequestItemViewModel row)
            {
                if (vm.SelectedPullRequest is not null)
                {
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                    WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible,
                        "physical Back returns to passive local list");
                }
                WaitFor(() => RowButton(row) is not null, "exact local row is mounted");
                Press(RowButton(row)!);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab,
                    "physical current selection opens exact PR Summary");
            }

            string[] Measure(PullRequestItemViewModel row)
            {
                var items = panel.FindControl<ItemsControl>("PullRequestReviewVerdicts")!;
                var length = row.Model.ReviewVerdicts!.Count;
                Require(ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab &&
                    row.HasReviewVerdicts == (length > 0), "current exact reviewer roster owns native Summary");
                if (length == 0)
                {
                    WaitFor(() => !items.IsEffectivelyVisible && items.ItemCount == 0,
                        "native dismissed empty verdict roster not mounted");
                    return [];
                }
                TextBlock[] Rows() => items.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible && t.IsAttachedToVisualTree() && t.Bounds.Width > 0 &&
                        t.DataContext is string && t.Text == (string)t.DataContext).ToArray();
                WaitFor(() => items.IsEffectivelyVisible && ReferenceEquals(items.DataContext, row) &&
                    items.ItemCount == length && Rows().Length == length,
                    "actual native Summary renders exact passive verdict count and owner");
                var blocks = Rows();
                foreach (var block in blocks)
                {
                    block.BringIntoView();
                    Pump(75);
                    Require(block.IsAttachedToVisualTree() && block.IsEffectivelyVisible &&
                        block.TranslatePoint(new Point(block.Bounds.Width / 2, block.Bounds.Height / 2), window) is { } p &&
                        p.X >= 0 && p.X <= window.Bounds.Width && p.Y >= 0 && p.Y <= window.Bounds.Height,
                        "actual measured label is in native window geometry");
                }
                Require(Immutable() && blocks.Select(t => t.Text).SequenceEqual(items.Items.Cast<string>()),
                    "visible passive label identities are exact and source remains unchanged");
                return blocks.Select(t => t.Text ?? "").ToArray();
            }

            void Press(Control targetControl)
            {
                targetControl.BringIntoView();
                Point point = default;
                WaitFor(() => targetControl.IsEffectivelyVisible && targetControl.IsEffectivelyEnabled &&
                    targetControl.IsArrangeValid && targetControl.Bounds.Width > 0 && targetControl.Bounds.Height > 0 &&
                    window.InputHitTest(point = Center(targetControl, window)) is Visual hit &&
                    (ReferenceEquals(hit, targetControl) || targetControl.IsVisualAncestorOf(hit)),
                    "physical pointer targets exact current local row control");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
        }
        finally
        {
            ChatBrowserLink.SetLauncher(window, null);
            window.Close();
            vm.CloseOrchestration();
            UiText.SetLanguage(priorLanguage);
        }

        PullRequestDetail Model(int number, string title, string reviews,
            IReadOnlyList<PullRequestActivityEvent>? timeline)
        {
            var json = $$"""
                [{"number":{{number}},"title":"{{title}}","state":"OPEN","url":"{{home.AbsoluteUri}}pull/{{number}}",
                  "body":"Already received synthetic passive summary.","updatedAt":"2026-10-10T10:05:00Z","reviewRequests":[{"login":"julius"}],
                  "statusCheckRollup":[{"name":"build","status":"COMPLETED","conclusion":"SUCCESS"}],
                  "reviews":[{{reviews}}]}]
                """;
            var row = GitHubSourceControlService.ParsePullRequestDetailsJson(json, repo).Single();
            Require(row.ActivityTimeline is null && row.IssueReferenceRepository is null,
                "ordinary parser never claims a live timeline receipt");
            return row with { ActivityTimeline = timeline, IssueReferenceRepository = home };
        }

        PullRequestActivityEvent[] Timeline(params PullRequestActivityEvent[] rows) =>
            [.. rows.Append(new("created", "opened", opened, "")).OrderByDescending(row => row.At)];

        static PullRequestActivityEvent Commit(DateTimeOffset at) =>
            new("abc1234", "commit", at, "Update");

        static PullRequestActivityEvent Review(string id, string user, string state, DateTimeOffset at)
        {
            var comment = new PullRequestCommentItem(user, "", at)
                { ActivityReviewState = state, ActivityObservationId = id };
            return new(id, "review", at, "", comment);
        }
    }
}
