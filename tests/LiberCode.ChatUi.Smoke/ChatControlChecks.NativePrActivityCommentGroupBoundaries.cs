using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
    internal static void NativePrActivityCommentGroupBoundaries(bool dark)
    {
        // Final-only native boundaries for the exact loaded PR activity group.
        // Synthetic canonical positive issue-comment URLs only, no live provider.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string repository = "owner/repo";
        const string peerRepository = "owner/peer";
        const string url = "https://github.com/owner/repo/pull/1";
        string[] labels = Enumerable.Range(0, 15).Select(i => $"Note {i}").ToArray();
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        using var fixture = new TempInspectorFindDirectory();
        Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty").FullName);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated mounted PR fixture has updates disabled");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR", ActivePullRequestSubTab = "Activity", IsRightPanelOpen = true,
            IsPrActivityNewestFirst = false
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var window = new Window
        {
            Width = 680, Height = 430,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light
        };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        try
        {
            window.Show(); window.Activate(); Pump(160);
            var (first, firstScroll) = Mount(repository);
            RequireClosed(first, firstScroll, "first actual native group starts closed and at top");
            var oldDisclosure = Disclosure(firstScroll, first)!;
            ClickOwned(oldDisclosure);
            WaitFor(() => VisibleBodies(firstScroll, first).SequenceEqual(labels) && firstScroll.Extent.Height > 600,
                "explicit original group opens its fifteen exact literal comments");
            firstScroll.Offset = new Vector(firstScroll.Offset.X, 122);
            Pump(180);
            Require(Math.Abs(firstScroll.Offset.Y - 122) < 1 && launches.Count == 0,
                "actual first group records its physical reading offset");

            var (peer, peerScroll) = Mount(peerRepository);
            Require(peer.Number == first.Number && peer.Url != first.Url &&
                !oldDisclosure.IsAttachedToVisualTree(), "same-number peer is another actual PR and old disclosure retired");
            RequireClosed(peer, peerScroll, "other repository's same-number PR does not inherit original open state or offset");
            ClickOwned(Disclosure(peerScroll, peer)!);
            WaitFor(() => VisibleBodies(peerScroll, peer).SequenceEqual(labels),
                "explicit current peer disclosure opens the peer's own loaded group");
            peerScroll.Offset = new Vector(peerScroll.Offset.X, 31);
            Pump(180);
            Require(Math.Abs(peerScroll.Offset.Y - 31) < 1 && launches.Count == 0,
                "peer group records a separate reading offset");
            Console.WriteLine("native PR activity group boundary peer: same-number foreign repository has independent scope and offset");

            var (changed, changedScroll) = Mount(repository, count: 16);
            Require(changed.Url == first.Url && changed.Comments.Count == 16,
                "changed group is same exact PR but a fresh sixteen-comment observation");
            RequireClosed(changed, changedScroll, "changed membership cannot inherit exact former group open state or scroll");
            Console.WriteLine("native PR activity group boundary membership: changed exact snapshot starts closed at top");

            var (original, originalScroll) = Mount(repository);
            WaitFor(() => Disclosure(originalScroll, original) is not null &&
                VisibleBodies(originalScroll, original).SequenceEqual(labels) && Math.Abs(originalScroll.Offset.Y - 122) < 1,
                "returning to original exact PR group restores its independent opened state and offset");
            var (peerAgain, peerAgainScroll) = Mount(peerRepository);
            WaitFor(() => Disclosure(peerAgainScroll, peerAgain) is not null &&
                VisibleBodies(peerAgainScroll, peerAgain).SequenceEqual(labels) && Math.Abs(peerAgainScroll.Offset.Y - 31) < 1,
                "returning to the peer restores its own independent expanded offset");
            Console.WriteLine("native PR activity group boundary restore: both exact opened groups retain independent offsets");

            foreach (var variant in new[] { "unknown", "duplicate", "null-time", "foreign" })
            {
                var (fallback, fallbackScroll) = Mount(repository, malformed: variant);
                var ordered = fallback.CommentsOldestFirst.Select(comment => comment.Body).ToArray();
                WaitFor(() => Disclosure(fallbackScroll, fallback) is null &&
                    VisibleBodies(fallbackScroll, fallback).SequenceEqual(ordered),
                    "ambiguous or unsupported loaded comment metadata keeps the existing complete flat Activity: " + variant);
                Require(fallback.Comments.Count == 15 && fallback.Comments.Select(c => c.Body).SequenceEqual(labels) &&
                    launches.Count == 0,
                    "flat fallback keeps every exact body without creating navigation or data changes");
                Console.WriteLine("native PR activity group boundary flat: " + variant);
            }

            var (summaryOwner, summaryScroll) = Mount(repository);
            WaitFor(() => Disclosure(summaryScroll, summaryOwner) is not null &&
                VisibleBodies(summaryScroll, summaryOwner).SequenceEqual(labels) && Math.Abs(summaryScroll.Offset.Y - 122) < 1,
                "flat fallback variants did not overwrite the original exact grouped reading scope");
            OpenTab(summaryScroll, "Summary");
            WaitFor(() => workspace.IsPrSummarySubTab && VisibleBodies(summaryScroll, summaryOwner).SequenceEqual(labels.Reverse()),
                "actual Summary retains all literal loaded comments and its independent newest-first order");
            var summaryRows = summaryScroll.GetVisualDescendants().OfType<PullRequestSummaryCommentView>()
                .Where(row => row.IsEffectivelyVisible).ToArray();
            Require(summaryRows.Length == 15, "Summary retains its fifteen actual independent native comment disclosures");
            OpenTab(summaryScroll, "Activity");
            WaitFor(() => workspace.IsPrActivitySubTab && Disclosure(summaryScroll, summaryOwner) is not null &&
                VisibleBodies(summaryScroll, summaryOwner).SequenceEqual(labels),
                "Summary navigation never changes the Activity group open state or oldest-first order");
            Require(launches.Count == 0 && workspace.ActiveThread is null &&
                summaryOwner.Comments.Select(c => c.Body).SequenceEqual(labels) &&
                summaryOwner.Comments.Select(c => c.IssueCommentUrl).SequenceEqual(Enumerable.Range(1, 15)
                    .Select(i => url + "#issuecomment-" + i.ToString(CultureInfo.InvariantCulture))),
                "all exact group/sidebar navigation is passive; no browser launches, conversation, source or authority changes");
            Console.WriteLine("native PR activity group boundaries accepted: peer and snapshot isolation, exact restore, flat refusals, Summary unchanged");

            void RequireClosed(PullRequestItemViewModel row, ScrollViewer scroll, string description)
            {
                WaitFor(() => Disclosure(scroll, row) is { IsEffectivelyEnabled: true } &&
                    VisibleBodies(scroll, row).Length == 0 && Math.Abs(scroll.Offset.Y) < 1, description);
            }

            void ClickOwned(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } hitPoint &&
                    window.InputHitTest(hitPoint) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual current native disclosure or tab owns the physical pointer hit");
                Click(window, button, 220);
            }

            void OpenTab(ScrollViewer scroll, string tab)
            {
                var button = scroll.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && ReferenceEquals(b.Command, workspace.SelectPullRequestSubTabCommand) &&
                    Equals(b.CommandParameter, tab));
                ClickOwned(button);
            }

            (PullRequestItemViewModel Row, ScrollViewer Scroll) Mount(string repo, int count = 15, string? malformed = null)
            {
                var prUrl = "https://github.com/" + repo + "/pull/1";
                var bodies = Enumerable.Range(0, count).Select(i => $"Note {i}").ToArray();
                var times = Enumerable.Range(0, count).Select(i => new DateTimeOffset(2026, 10, 1, 0, i, 0, TimeSpan.Zero)).ToArray();
                var addresses = Enumerable.Range(1, count).Select(i => prUrl + "#issuecomment-" +
                    i.ToString(CultureInfo.InvariantCulture)).ToArray();
                var json = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        number = 1, title = "Synthetic PR", state = "OPEN", url = prUrl,
                        headRefName = "feature", baseRefName = "main", additions = 1, deletions = 0, changedFiles = 1,
                        body = "", updatedAt = "2026-09-01T00:00:00Z",
                        comments = bodies.Select((body, i) => new
                        {
                            id = i.ToString(CultureInfo.InvariantCulture),
                            author = new { login = "teammate" }, body,
                            createdAt = i == count - 1 && malformed == "null-time" ? null : times[i].ToString("O", CultureInfo.InvariantCulture),
                            url = i != count - 1 ? addresses[i] : malformed switch
                            {
                                "unknown" => null,
                                "duplicate" => addresses[0],
                                "foreign" => "https://github.com/foreign/repo/pull/1#issuecomment-15",
                                _ => addresses[i]
                            }
                        }).ToArray()
                    }
                });
                var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson", BindingFlags.Static | BindingFlags.NonPublic)!
                    ?? throw new InvalidOperationException("missing existing pure PR parser");
                var model = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [json, repo])!).Single();
                Require(model.Number == 1 && model.Repository == repo && model.Url == prUrl && model.Author.Length == 0 &&
                    model.Comments is { } parsed && parsed.Count == count &&
                    parsed.Select(c => c.Author).SequenceEqual(Enumerable.Repeat("teammate", count)) &&
                    parsed.Select(c => c.Body).SequenceEqual(bodies) &&
                    parsed.Take(count - 1).Select(c => c.CreatedAt).SequenceEqual(times.Take(count - 1).Select(t => (DateTimeOffset?)t)) &&
                    parsed.Take(count - 1).Select(c => c.IssueCommentUrl).SequenceEqual(addresses.Take(count - 1)) &&
                    (malformed == "null-time" ? parsed[^1].CreatedAt is null : parsed[^1].CreatedAt == times[^1]) &&
                    (malformed switch
                    {
                        "unknown" or "foreign" => parsed[^1].IssueCommentUrl is null,
                        "duplicate" => parsed[^1].IssueCommentUrl == addresses[0],
                        _ => parsed[^1].IssueCommentUrl == addresses[^1]
                    }), "pure parser exercises the exact known and deliberately unqualified loaded observations without I/O");
                window.Content = null;
                var row = new PullRequestItemViewModel(model);
                workspace.InspectorRecentPullRequests.Clear();
                workspace.InspectorRecentPullRequests.Add(row);
                workspace.SelectedPullRequest = row;
                var panel = new RightPanelTabs { DataContext = workspace };
                window.Content = panel;
                Pump(220);
                var scroll = panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
                WaitFor(() => scroll.IsEffectivelyVisible && scroll.Viewport.Height > 0 &&
                    ReferenceEquals(workspace.SelectedPullRequest, row) && workspace.IsPrActivitySubTab,
                    "real native selected PR activity scroll is mounted for exact new observation");
                return (row, scroll);
            }
            static string[] VisibleBodies(ScrollViewer scroll, PullRequestItemViewModel row) =>
                scroll.GetVisualDescendants().OfType<MarkdownBody>()
                    .Where(body => body.IsEffectivelyVisible && body.Bounds.Height > 0 &&
                        body.DataContext is PullRequestCommentItem item && row.Comments.Any(c => ReferenceEquals(item, c)))
                    .Select(body => body.SourceText).ToArray();
            static Button? Disclosure(ScrollViewer scroll, PullRequestItemViewModel row) =>
                scroll.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                    (AutomationProperties.GetName(button) == row.CommentsHeaderLabel ||
                     button.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text == row.CommentsHeaderLabel)));
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }
}
