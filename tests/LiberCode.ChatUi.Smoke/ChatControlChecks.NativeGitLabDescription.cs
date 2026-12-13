using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen PullRequestMarkdown.browser.test.tsx:50. Actual inspector, local Git + in-memory GETs only.
    internal static void NativeGitLabDescription()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string soft = "first line\nsecond line";
        const string structured = "one  \r\ntwo\\\r\nthree\n\n~~~\ncode A\ncode B\n~~~\n\n- alpha\n- beta" +
            "\n\n![screenshot](https://invalid.example/photo.png)\n\n[caption](https://invalid.example/)";
        using var folder = new GitLabSmokeFolder();
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        using var fake = new DescriptionListFixture(soft, structured);
        using var client = new HttpClient(fake);
        var service = typeof(GitLabReviewService).GetConstructor(hidden, null, [typeof(HttpClient)], null)!.Invoke([client]);
        typeof(MainWindowViewModel).GetField("_inspectorGitLab", hidden)!.SetValue(workspace, service);
        Require(AddLocalProjectFixture(workspace, folder.Path) is null, "the disposable local checkout is selected");
        workspace.IsRightPanelOpen = true;
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 860, Height = 970, Content = panel };
        window.Show();
        try
        {
            Pump(150);
            Press(panel.FindControl<Button>("OpenGitLabInspectorButton")!);
            Press(panel.FindControl<Button>("IdentifyGitLabProjectButton")!);
            Wait(() => workspace.HasGitLabConsent && !workspace.GitLabBusy);
            Require(workspace.GitLabEndpoint == "https://gitlab.com/demo/view" && fake.Reads == 0,
                "the selected GitLab project is identified locally");
            var token = panel.FindControl<TextBox>("GitLabTokenBox")!;
            token.Text = "glpat-inert-list";
            Pump(70);
            Press(panel.FindControl<Button>("ReadGitLabProjectButton")!);
            Wait(() => !workspace.GitLabBusy && workspace.GitLabRows.Count == 2);
            Require(token.Text == "" && fake.Reads == 3 && !Bodies().Any() &&
                workspace.GitLabRows.Select(row => row.Reference).SequenceEqual(["!7", "!8"]) &&
                VisibleRows("ReadGitLabMergeRequestPermissionsButton").Count() == 2,
                "the two actual GitLab merge rows are mounted and the one-read credential is cleared");
            Require(VisibleRows("ToggleGitLabDescription").Count() == 2,
                "the two mounted GitLab merge rows need local description disclosures");

            var first = Toggle("!7");
            Press(first);
            var body = Bodies().Single();
            var prose = body.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(first.IsChecked == true && body.SourceText == soft && prose.IsEffectivelyVisible &&
                Rendered(prose) == "first line second line" && prose.TextLayout.TextLines.Count == 1,
                "the rendered GitLab paragraph joins the single soft break without changing its stored source");
            Press(first);
            Require(first.IsChecked == false && !Bodies().Any(), "collapsing removes the local Markdown view");
            Press(first);
            Press(Toggle("!8"));
            var next = Bodies().Single();
            var blocks = next.GetVisualDescendants().OfType<FindTextBlock>().Select(Rendered).ToArray();
            Require(first.IsChecked == false && next.SourceText == structured && blocks.Contains("one\ntwo\nthree") &&
                blocks.Any(text => text.Contains("code A\ncode B", StringComparison.Ordinal)) &&
                next.GetVisualDescendants().OfType<Grid>().Count(g => g.Classes.Contains("markdownListRow")) == 2 &&
                blocks.Contains("screenshot") && blocks.Contains("caption") &&
                !next.GetVisualDescendants().OfType<Image>().Any() &&
                !next.GetVisualDescendants().OfType<FindTextBlock>().Any(b => b.Inlines?.OfType<InlineUIContainer>().Any() == true),
                "explicit hard breaks, code and list structure survive; image and link stay inert captions");

            panel.FindControl<TextBox>("GitLabFilterBox")!.Text = "!7";
            Wait(() => workspace.GitLabRows.Count == 1);
            Require(!Bodies().Any() && Toggle("!7").IsChecked != true && fake.Reads == 3,
                "filtering drops the selected disclosure without a new request");
            Press(Toggle("!7"));
            Require(Bodies().Single().SourceText == soft, "a retained row still owns its exact snapshot");
            Press(panel.FindControl<Button>("IdentifyGitLabProjectButton")!);
            Wait(() => workspace.HasGitLabConsent && !workspace.GitLabBusy);
            Require(!Bodies().Any() && workspace.GitLabRows.Count == 0 && fake.Reads == 3,
                "renewing consent drops old content and never fetches it again");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        }

        IEnumerable<Button> VisibleRows(string name) => panel.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Name == name && button.IsEffectivelyVisible && button.DataContext is GitLabInspectorRow);
        ToggleButton Toggle(string reference) => VisibleRows("ToggleGitLabDescription").OfType<ToggleButton>()
            .Single(button => button.DataContext is GitLabInspectorRow row && row.Reference == reference);
        IEnumerable<MarkdownBody> Bodies() => panel.GetVisualDescendants().OfType<MarkdownBody>()
            .Where(body => body.IsEffectivelyVisible && body.DataContext is GitLabInspectorRow);
        static string Rendered(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
        void Press(Button button)
        {
            button.BringIntoView();
            Pump(80);
            Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "the mounted GitLab action is available");
            Click(window, button);
        }
        static void Wait(Func<bool> ready)
        {
            for (var elapsed = 0; elapsed < 6000 && !ready(); elapsed += 20) Pump(20);
            Require(ready(), "the local GitLab inspector completed its fixture operation");
            Pump(70);
        }
    }

    private sealed class DescriptionListFixture(string soft, string structured) : HttpMessageHandler
    {
        public int Reads { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Require(request.Method == HttpMethod.Get && uri.Scheme == "https" && uri.Host == "gitlab.com" &&
                request.Headers.GetValues("PRIVATE-TOKEN").Single() == "glpat-inert-list",
                "the fixture only accepts the scoped authenticated list");
            var response = (++Reads, uri.AbsolutePath) switch
            {
                (1, "/api/v4/projects/demo%2Fview") => """{"id":8,"path_with_namespace":"demo/view","web_url":"https://gitlab.com/demo/view"}""",
                (2, "/api/v4/projects/8/issues") => "[]",
                (3, "/api/v4/projects/8/merge_requests") when uri.Query.Contains("state=opened", StringComparison.Ordinal) =>
                    JsonSerializer.Serialize(new[] { Row(7, soft), Row(8, structured) }),
                _ => throw new InvalidOperationException("No detail or media request is allowed.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent(response, Encoding.UTF8, "application/json") });

            static object Row(int iid, string description) => new
            {
                project_id = 8, target_project_id = 8, source_project_id = 8, iid, title = $"Fixture request {iid}",
                state = "opened", web_url = $"https://gitlab.com/demo/view/-/merge_requests/{iid}", description,
                labels = Array.Empty<string>(), assignees = Array.Empty<string>(), reviewers = Array.Empty<string>(), draft = false
            };
        }
    }
}
