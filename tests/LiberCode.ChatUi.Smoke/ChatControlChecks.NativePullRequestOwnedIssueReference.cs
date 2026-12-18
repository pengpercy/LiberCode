using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePullRequestOwnedIssueReference()
    {
        const string host = "ghe.example.com";
        const string description = "Fixes #5 and [explicit #5](https://fixture.invalid/explicit).\n\n" +
            "Keep `#5` literal.\n\n```text\nignored #5\n```";
        var first = Observe("acme/web", $"https://{host}/acme/web/pull/7");
        var other = Observe("different/web", $"https://{host}/different/web/pull/7");
        var mismatch = Observe("acme/web", $"https://{host}/another/repo/pull/7");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR",
            IsRightPanelOpen = true,
            SelectedPullRequest = new PullRequestItemViewModel(first),
        };
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 850, Height = 940, Content = inspector };
        var payloads = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, payloads.Add);
        window.Show();
        try
        {
            Pump(150);
            var markdown = inspector.GetVisualDescendants().OfType<MarkdownBody>().Single(control =>
                control.IsEffectivelyVisible && control.SourceText == description);
            Require(first.Repository == "acme/web" && first.Number == 7 && markdown.Bounds.Height > 0 &&
                Links().Any(button => AutomationProperties.GetName(button) == "explicit #5") && payloads.Count == 0,
                "the ordinary mounted description and explicit link were loaded by the GitHub route");
            Console.WriteLine("Native PR issue preflight: exact GitHub Enterprise observation reached the mounted description.");
            if (!Links().Any(button => AutomationProperties.GetName(button) == "#5"))
                Console.WriteLine("Native PR issue old outcome: only the explicit link rendered; the own-repository reference remained plain.");
            Require(Links().Any(button => AutomationProperties.GetName(button) == "#5"),
                "Native PR issue red: the mounted description must link an issue on this pull request's repository.");
            ClickIssue($"https://{host}/acme/web/issues/5");
            CheckLiteral();
            workspace.SelectedPullRequest = new PullRequestItemViewModel(other);
            Pump(150);
            ClickIssue($"https://{host}/different/web/issues/5");
            CheckLiteral();
            workspace.SelectedPullRequest = new PullRequestItemViewModel(mismatch);
            Pump(150);
            Require(markdown.SourceText == description && Links().Select(AutomationProperties.GetName)
                .SequenceEqual(["explicit #5"]) && payloads.Count == 2,
                "the same body must not keep a prior target when the advertised PR URL disagrees with the observed repository");
            var empty = new PullRequestItemViewModel(Observe("acme/web", $"https://{host}/acme/web/pull/7", "  \n  "));
            workspace.SelectedPullRequest = empty;
            Pump(150);
            Require(!string.IsNullOrWhiteSpace(empty.Body) && markdown.SourceText == empty.Body &&
                Links().Length == 0 && payloads.Count == 2,
                "the pre-existing localized empty-description fallback renders without retaining a prior hyperlink");
            Console.WriteLine("Native PR issue links: exact owned targets updated on same-body selection, source and links preserved.");

            Button[] Links() => markdown.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")).ToArray();
            void CheckLiteral()
            {
                var explicitLink = Links().Single(button => AutomationProperties.GetName(button) == "explicit #5");
                Require(markdown.SourceText == description &&
                    Equals(ToolTip.GetTip(explicitLink), "https://fixture.invalid/explicit") &&
                    Links().Select(AutomationProperties.GetName).SequenceEqual(["#5", "explicit #5"]) &&
                    markdown.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                        block.Classes.Contains("markdownCodeText") &&
                        (block.Text == "ignored #5" ||
                            block.Inlines?.OfType<Run>().Any(run => run.Text == "ignored #5") == true)),
                    "source stays identical; explicit hrefs and code stay outside the derived reference route");
            }
            void ClickIssue(string expected)
            {
                var issue = Links().Single(button => AutomationProperties.GetName(button) == "#5");
                var before = payloads.Count;
                Require(Equals(ToolTip.GetTip(issue), expected) && issue.Bounds.Width > 0,
                    "the exact owner-derived URL is present on the mounted hyperlink");
                Click(window, issue);
                Require(payloads.Count == before + 1 && payloads[^1].AbsoluteUri == expected,
                    "the normal link interaction hands off only the exact target to the fixture sink");
            }
        }
        finally { window.Close(); }

        static PullRequestDetail Observe(string repository, string url, string? bodyOverride = null)
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartArray();
                json.WriteStartObject();
                json.WriteNumber("number", 7);
                json.WriteString("title", "Fixture pull request");
                json.WriteString("url", url);
                json.WriteString("body", bodyOverride ?? description);
                json.WriteEndObject();
                json.WriteEndArray();
            }
            var response = Encoding.UTF8.GetString(buffer.ToArray());
            var listed = false;
            var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, command, args, _, _, _) =>
            {
                if (command == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, $"origin https://{host}/{repository}.git (fetch)\n", ""));
                if (command == "git" && args.SequenceEqual(["config", "--get-regexp", @"^remote\..*\.gh-resolved$"]))
                    return Task.FromResult((0, "remote.origin.gh-resolved base\n", ""));
                Require(command == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", $"{host}/{repository}"]) && !listed,
                    "only the bounded fake GitHub list for the exact independently resolved repository is admitted");
                listed = true;
                return Task.FromResult((0, response, ""));
            }));
            var result = service.GetRecentPullRequestSnapshotAsync("offline-fixture").GetAwaiter().GetResult();
            Require(listed && result.Error is null && result.VerifiedRepository == $"{host}/{repository}",
                "the structured repository came from the real GitHub service's offline command seam");
            return result.Items.Single();
        }
    }
}
