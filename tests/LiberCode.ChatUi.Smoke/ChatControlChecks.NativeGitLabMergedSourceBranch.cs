using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeGitLabMergedSourceBranch()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var folder = new GitLabSmokeFolder();
        folder.Run("remote", "set-url", "origin", "https://gitlab.com/acme/web.git");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        using var fake = new MergedBranchPermissionFixture();
        using var client = new HttpClient(fake);
        var service = typeof(GitLabReviewService).GetConstructor(hidden, null, [typeof(HttpClient)], null)!.Invoke([client]);
        typeof(MainWindowViewModel).GetField("_inspectorGitLab", hidden)!.SetValue(workspace, service);
        Require(AddLocalProjectFixture(workspace, folder.Path) is null, "the fixture project is admitted in the usual native route");
        workspace.IsRightPanelOpen = true;
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 860, Height = 940, Content = panel };
        window.Show();
        try
        {
            Pump(160);
            ClickNamed("OpenGitLabInspectorButton");
            ClickNamed("IdentifyGitLabProjectButton");
            Wait(() => workspace.HasGitLabConsent && !workspace.GitLabBusy, "the exact GitLab origin is identified locally");
            Require(workspace.GitLabEndpoint == "https://gitlab.com/acme/web" && fake.PinnedRequests == 0,
                "the read-only panel sends nothing simply for identifying the project");
            var merged = panel.FindControl<Button>("ReadMergedGitLabRequestsButton");
            Require(merged is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the desktop can explicitly read merged GitLab requests and their scoped source-branch permission");
            var token = panel.FindControl<TextBox>("GitLabTokenBox")!;
            token.Text = "glpat-inert-proof";
            Pump(65);
            Click(window, merged!);
            Wait(() => !workspace.GitLabBusy && workspace.GitLabRows.Count == 2, "the actual filtered list contains only requested merged MRs");
            Require(fake.PinnedRequests == 2 && fake.GraphReads.Count == 0 && token.Text == "" &&
                workspace.GitLabRows.Select(row => row.Reference).SequenceEqual(["!7", "!8"]),
                "list request is scoped and no details or GraphQL are prefetched");
            Show("!7", "glpat-merged-seven");
            var status = panel.FindControl<TextBlock>("GitLabMergeRequestPermissionsStatus")!;
            Require(status.IsEffectivelyVisible && status.Text is { } allowed &&
                (allowed.EndsWith("GitLab 允许删除源分支", StringComparison.Ordinal) ||
                 allowed.EndsWith("GitLab permits deleting the source branch", StringComparison.Ordinal)),
                "the visible merged request displays the exact permission authorized by GitLab");
            Show("!8", "glpat-merged-eight");
            Require(status.IsEffectivelyVisible && status.Text is { } denied &&
                (denied.EndsWith("GitLab 不允许删除源分支", StringComparison.Ordinal) ||
                 denied.EndsWith("GitLab does not permit deleting the source branch", StringComparison.Ordinal)),
                "an explicit source-branch denial is not replaced by merge or label-admin permission");

            token.Text = "glpat-default-open";
            Pump(65);
            ClickNamed("ReadGitLabProjectButton");
            Wait(() => !workspace.GitLabBusy && workspace.GitLabRows.Count == 1 && workspace.GitLabRows[0].Reference == "!9",
                "the original list remains explicitly available for opened merge requests");
            Show("!9", "glpat-opened-nine");
            Require(status.IsEffectivelyVisible && status.Text is { } opened &&
                !opened.Contains("源分支", StringComparison.Ordinal) && !opened.Contains("source branch", StringComparison.OrdinalIgnoreCase),
                "the opened MR never shows an inapplicable branch-removal decision");
            Require(fake.GraphReads.SequenceEqual([("7", true, "glpat-merged-seven"), ("8", true, "glpat-merged-eight"),
                ("9", false, "glpat-opened-nine")]), "GraphQL reads only the bound selected row and query fields with the supplied one-read token");

            void SelectVisible(Button button)
            {
                button.BringIntoView();
                Pump(85);
                Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, "the native control is visible and enabled");
                Click(window, button);
            }
            void ClickNamed(string name) => SelectVisible(panel.FindControl<Button>(name)!);
            void Show(string reference, string once)
            {
                token.Text = once;
                Pump(60);
                var action = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "ReadGitLabMergeRequestPermissionsButton" && button.IsEffectivelyVisible &&
                    button.DataContext is GitLabInspectorRow row && row.Reference == reference);
                var expected = fake.GraphReads.Count + 1;
                SelectVisible(action);
                Wait(() => !workspace.GitLabBusy && fake.GraphReads.Count == expected && workspace.HasGitLabMergeRequestPermissionsStatus,
                    "the actual selected GitLab permission read finished exactly once");
                Require(token.Text == "", "the synthetic one-read token is no longer in the editor");
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        }

        static void Wait(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 6000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class MergedBranchPermissionFixture : HttpMessageHandler
    {
        public int PinnedRequests { get; private set; }
        public List<(string Iid, bool HasBranchFields, string? Credential)> GraphReads { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Require(uri.Scheme == "https" && uri.Host == "gitlab.com", "the in-memory handler never accepts another host");
            PinnedRequests++;
            string response;
            if (request.Method == HttpMethod.Post)
            {
                Require(uri.AbsolutePath == "/api/graphql" && uri.Query.Length == 0, "the only POST is the fixed read-only GraphQL endpoint");
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var variables = json.RootElement.GetProperty("variables");
                var iid = variables.GetProperty("iid").GetString()!;
                var query = json.RootElement.GetProperty("query").GetString()!;
                var branch = query.Contains("removeSourceBranch", StringComparison.Ordinal);
                Require(variables.GetProperty("fullPath").GetString() == "acme/web" && iid is "7" or "8" or "9" &&
                    query.StartsWith("query ", StringComparison.Ordinal) && branch == (iid != "9"),
                    "the request is only an exact owned permission query, asking branch permission only for merged rows");
                GraphReads.Add((iid, branch, request.Headers.Authorization?.Parameter));
                response = iid == "9"
                    ? """{"data":{"project":{"fullPath":"acme/web","mergeRequest":{"iid":"9","userPermissions":{"adminMergeRequest":true}}}}}"""
                    : JsonSerializer.Serialize(new
                    {
                        data = new { project = new { fullPath = "acme/web", mergeRequest = new
                        {
                            iid, state = "merged", sourceBranch = "feat/page", diffHeadSha = "head",
                            userPermissions = new { adminMergeRequest = true, removeSourceBranch = iid == "7" }
                        } } }
                    });
            }
            else
            {
                Require(request.Method == HttpMethod.Get, "nothing modifies the real forge API");
                response = uri.AbsolutePath switch
                {
                    "/api/v4/projects/acme%2Fweb" => """{"id":8,"path_with_namespace":"acme/web","web_url":"https://gitlab.com/acme/web"}""",
                    "/api/v4/projects/8/issues" when uri.Query.Contains("state=opened", StringComparison.Ordinal) => "[]",
                    "/api/v4/projects/8/merge_requests" when uri.Query.Contains("state=merged", StringComparison.Ordinal) =>
                        "[" + Row(7, "merged") + "," + Row(8, "merged") + "]",
                    "/api/v4/projects/8/merge_requests" when uri.Query.Contains("state=opened", StringComparison.Ordinal) =>
                        "[" + Row(9, "opened") + "]",
                    "/api/v4/projects/8/merge_requests/7" => Row(7, "merged"),
                    "/api/v4/projects/8/merge_requests/8" => Row(8, "merged"),
                    "/api/v4/projects/8/merge_requests/9" => Row(9, "opened"),
                    _ => throw new InvalidOperationException("Unexpected fixture GitLab request.")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
                { RequestMessage = request, Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
        private static string Row(int number, string state) => JsonSerializer.Serialize(new
        {
            project_id = 8, target_project_id = 8, source_project_id = 8, iid = number, title = $"Fixture merge request {number}",
            state, web_url = $"https://gitlab.com/acme/web/-/merge_requests/{number}",
            labels = Array.Empty<string>(), assignees = Array.Empty<string>(), reviewers = Array.Empty<string>(),
            draft = false, source_branch = "feat/page", diff_refs = new { head_sha = "head" },
            user = new { can_merge = true }
        });
    }
}
