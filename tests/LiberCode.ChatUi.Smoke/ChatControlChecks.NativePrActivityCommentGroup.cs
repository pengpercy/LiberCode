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
    internal static void NativePrActivityCommentGroup(bool dark)
    {
        // Frozen PullRequestTimelineTab.browser.test.tsx:270 / 6e9f1c7fa079ec31.
        // Same 15 issue-comment bodies, author and minute timestamps; native
        // parser requires positive decimal anchors, so use indices 1..15 rather
        // than the browser's synthetic 0..14. Empty PR author avoids avatar IO.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string repo = "owner/repo";
        const string url = "https://github.com/owner/repo/pull/1";
        var labels = Enumerable.Range(0, 15).Select(i => $"Note {i}").ToArray();
        var timestamps = Enumerable.Range(0, 15).Select(i =>
            new DateTimeOffset(2026, 10, 1, 0, i, 0, TimeSpan.Zero)).ToArray();
        var addresses = Enumerable.Range(1, 15).Select(i => url + "#issuecomment-" +
            i.ToString(CultureInfo.InvariantCulture)).ToArray();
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
            var (first, firstScroll) = Mount();
            var group = Disclosure(firstScroll, first);
            var visible = VisibleBodies(firstScroll, first);
            var flat = group is null && visible.SequenceEqual(labels);
            var collapsed = group is { IsEffectivelyEnabled: true } && visible.Length == 0;
            Require(launches.Count == 0 && ReferenceEquals(workspace.SelectedPullRequest, first) &&
                first.Comments.Count == 15 && (flat || collapsed),
                "the actual mounted selected PR shows either the old exact flat issue comments or one closed owned group");
            Console.WriteLine("native PR activity comment group preflight: selected synthetic PR, 15 exact loaded issue comments, no browser or provider actions");
            Console.WriteLine($"native PR activity comment group observed: flat={flat};closed-group={collapsed}");
            Require(collapsed,
                "native PR activity comment group red: loaded exact issue comments must begin in one closed disclosure");

            group!.BringIntoView();
            Pump(100);
            var point = group.TranslatePoint(new Point(group.Bounds.Width / 2, group.Bounds.Height / 2), window);
            Require(point is { } hitPoint && window.InputHitTest(hitPoint) is Visual hit &&
                (ReferenceEquals(hit, group) || group.IsVisualAncestorOf(hit)),
                "the actual current disclosure owns a physical pointer hit");
            Click(window, group, 220);
            WaitFor(() => VisibleBodies(firstScroll, first).SequenceEqual(labels) && firstScroll.Extent.Height > 600,
                "explicit native disclosure expands all exact issue comments in the original oldest order");
            firstScroll.Offset = new Vector(firstScroll.Offset.X, 122);
            Pump(180);
            Require(Math.Abs(firstScroll.Offset.Y - 122) < 1 && launches.Count == 0 &&
                first.Comments.Select(c => c.Body).SequenceEqual(labels),
                "actual expanded activity owns its reading offset while raw loaded comments remain unchanged");

            var (remounted, remountedScroll) = Mount();
            Require(!ReferenceEquals(first, remounted) && remounted.Model.Url == first.Model.Url &&
                remounted.Comments.Select(c => c.Body).SequenceEqual(labels),
                "fresh native PR DTO and view share only the same selected identity and literal observations");
            WaitFor(() => Disclosure(remountedScroll, remounted) is not null &&
                VisibleBodies(remountedScroll, remounted).SequenceEqual(labels) &&
                Math.Abs(remountedScroll.Offset.Y - 122) < 1,
                "remounted native Activity restores its explicitly opened comment disclosure and exact reading offset");
            Require(launches.Count == 0 && workspace.ActiveThread is null && remounted.Comments.Select(c => c.IssueCommentUrl).SequenceEqual(addresses),
                "activity disclosure and remount never launch a browser, navigate a conversation or change loaded comment anchors");
            Console.WriteLine("native PR activity comment group accepted: actual disclosure, 15 literal comments, same-PR remount and offset 122");

            (PullRequestItemViewModel Row, ScrollViewer Scroll) Mount()
            {
                var json = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        number = 1, title = "Synthetic PR", state = "OPEN", url,
                        headRefName = "feature", baseRefName = "main", additions = 1, deletions = 0, changedFiles = 1,
                        body = "", updatedAt = "2026-09-01T00:00:00Z",
                        comments = labels.Select((body, i) => new
                        {
                            id = i.ToString(CultureInfo.InvariantCulture),
                            author = new { login = "teammate" }, body,
                            createdAt = timestamps[i].ToString("O", CultureInfo.InvariantCulture), url = addresses[i]
                        }).ToArray()
                    }
                });
                var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson", BindingFlags.Static | BindingFlags.NonPublic)!
                    ?? throw new InvalidOperationException("missing existing pure PR parser");
                var model = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [json, repo])!).Single();
                Require(model.Number == 1 && model.Repository == repo && model.Url == url && model.Author.Length == 0 &&
                    model.Comments is { Count: 15 } parsed &&
                    parsed.Select(c => c.Author).SequenceEqual(Enumerable.Repeat("teammate", 15)) &&
                    parsed.Select(c => c.Body).SequenceEqual(labels) &&
                    parsed.Select(c => c.CreatedAt).SequenceEqual(timestamps.Select(t => (DateTimeOffset?)t)) &&
                    parsed.Select(c => c.IssueCommentUrl).SequenceEqual(addresses),
                    "existing pure parser validates all exact known native positive comment anchors and timestamps without IO");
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
                    "the real native selected PR Activity scroll surface is mounted");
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
