using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void GitLabInspectorReadOnly(bool rateLimited = false, bool exactReferences = false, bool honorCooldown = false)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var folder = new GitLabSmokeFolder();
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        var now = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        if (honorCooldown)
        {
            Func<DateTimeOffset> clock = () => now;
            typeof(MainWindowViewModel).GetField("_gitLabClock", BindingFlags.Instance | BindingFlags.NonPublic)?
                .SetValue(workspace, clock);
        }
        using var handler = new GitLabSmokeHttp(rateLimited, exactReferences, honorCooldown);
        using var client = new HttpClient(handler);
        var service = typeof(GitLabReviewService).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(HttpClient)], null)!.Invoke([client]);
        typeof(MainWindowViewModel).GetField("_inspectorGitLab", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(workspace, service);
        Require(AddLocalProjectFixture(workspace, folder.Path) is null, "the disposable local project is selected");

        workspace.IsRightPanelOpen = true;
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 700, Height = 790, Content = inspector };
        window.Show();
        try
        {
            Pump(120);
            ClickButton("OpenGitLabInspectorButton");
            Require(workspace.IsGitLabTab && handler.Requests.Count == 0, "opening the GitLab tab never makes a request");
            var read = inspector.FindControl<Button>("ReadGitLabProjectButton")!;
            Require(!read.IsEffectivelyVisible, "external reads unavailable until current origin is confirmed locally");

            ClickButton("IdentifyGitLabProjectButton");
            WaitFor(() => workspace.HasGitLabConsent);
            Require(workspace.GitLabEndpoint == "https://gitlab.com/demo/view" && handler.Requests.Count == 0 &&
                read.IsEffectivelyVisible && read.IsEnabled, "actual identify button shows the exact origin with zero network requests");

            var token = inspector.FindControl<TextBox>("GitLabTokenBox")!;
            token.Text = "glpat-smoke-fake";
            Pump(70);
            ClickButton("ReadGitLabProjectButton");
            if (rateLimited)
            {
                WaitFor(() => handler.Requests.Count == 3 && !workspace.GitLabBusy);
                Require(workspace.GitLabRows.Count == 0 && token.Text == "" &&
                    (workspace.GitLabStatus.Contains("24 秒", StringComparison.Ordinal) ||
                     workspace.GitLabStatus.Contains("24 seconds", StringComparison.Ordinal)) &&
                    !workspace.GitLabStatus.Contains("internal-marker", StringComparison.Ordinal),
                    "the native inspector reports the supplied retry delay without showing partial rows or raw errors");
                if (honorCooldown)
                {
                    now = now.AddSeconds(6);
                    token.Text = "glpat-still-inert";
                    Pump(65);
                    ClickButton("ReadGitLabProjectButton");
                    Pump(160);
                    Require(handler.Requests.Count == 3 && token.Text == "glpat-still-inert",
                        "A manual GitLab retry during Retry-After makes no second request.");
                    Require(workspace.GitLabStatus.Contains("18 秒", StringComparison.Ordinal) ||
                        workspace.GitLabStatus.Contains("18 seconds", StringComparison.Ordinal),
                        "an explicit retry shows the remaining time rather than the original delay");
                    now = now.AddSeconds(19);
                    ClickButton("ReadGitLabProjectButton");
                    WaitFor(() => handler.Requests.Count == 6 && workspace.GitLabRows.Count == 3);
                    Require(token.Text == "" && handler.Requests[3].Token == "glpat-still-inert",
                        "once the deadline expires, only the next explicit request consumes the one-read token");
                    token.Text = "glpat-second-window";
                    Pump(65);
                    ClickButton("ReadGitLabProjectButton");
                    WaitFor(() => handler.Requests.Count == 9 && !workspace.GitLabBusy);
                    folder.Run("remote", "set-url", "origin", "https://gitlab.com/demo/other.git");
                    token.Text = "glpat-do-not-forward";
                    Pump(65);
                    ClickButton("ReadGitLabProjectButton");
                    WaitFor(() => !workspace.HasGitLabConsent);
                    Require(handler.Requests.Count == 9 && token.Text == "" && workspace.GitLabRows.Count == 0,
                        "a changed origin revokes the old consent during cooldown without forwarding the token");
                }
                return;
            }
            if (exactReferences)
            {
                WaitFor(() => workspace.GitLabRows.Count == 5);
                var search = inspector.FindControl<TextBox>("GitLabFilterBox")!;
                search.Text = "#3";
                Pump(75);
                Require(workspace.GitLabRows.Select(row => row.Reference).SequenceEqual(["#3"]),
                    "A GitLab issue reference matches its exact iid, not a longer number.");
                search.Text = "3";
                Pump(75);
                Require(workspace.GitLabRows.Select(row => row.Reference).Order(StringComparer.Ordinal).SequenceEqual(["!3", "#3"]),
                    "a bare iid finds both a matching issue and a matching merge request");
                search.Text = "!3";
                Pump(75);
                Require(workspace.GitLabRows.Single().Reference == "!3", "the merge request prefix cannot select an issue");
                search.Text = "#";
                Pump(75);
                Require(workspace.GitLabRows.Select(row => row.Reference).Order(StringComparer.Ordinal).SequenceEqual(["#3", "#30"]),
                    "an issue prefix on its own keeps only issues");
                search.Text = "already";
                Pump(75);
                Require(workspace.GitLabRows.Single().Reference == "!4" && handler.Requests.Count == 3,
                    "text search keeps its normal behavior without making an extra request");
                return;
            }
            WaitFor(() => workspace.GitLabRows.Count == 3);
            Require(token.Text == "" &&
                handler.Requests.Count == 3 && handler.Requests.All(request => request.Method == HttpMethod.Get &&
                    request.Host == "gitlab.com" && request.Token == "glpat-smoke-fake"),
                "actual load reads only exact GitLab project via GET with a one-read token");

            var forkBadges = inspector.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.Text is "来自派生仓库" or "From a fork")
                .ToArray();
            Require(forkBadges.Length == 1 && forkBadges[0].DataContext is GitLabInspectorRow { Reference: "!4" } &&
                    handler.Requests.Count == 3,
                "The GitLab inspector labels only the confirmed cross-project merge request without more requests");

            inspector.FindControl<CheckBox>("GitLabOnlyTriageToggle")!.IsChecked = true;
            Pump(70);
            Require(workspace.GitLabRows.Single().Reference == "#3", "local triage excludes reviewed merge requests");
            inspector.FindControl<TextBox>("GitLabFilterBox")!.Text = "no-match";
            Pump(70);
            Require(workspace.GitLabRows.Count == 0 && handler.Requests.Count == 3, "local filters never contact GitLab");

            folder.Run("remote", "set-url", "origin", "https://gitlab.com/demo/other.git");
            token.Text = "glpat-should-not-send";
            Pump(50);
            ClickButton("ReadGitLabProjectButton");
            WaitFor(() => !workspace.HasGitLabConsent);
            Require(handler.Requests.Count == 3 && workspace.GitLabRows.Count == 0 && token.Text == "",
                "a changed origin revokes the previous UI consent before any more requests");
            workspace.ToggleRightPanelCommand.Execute(null);
            Require(workspace.GitLabEndpoint.Length == 0 && workspace.GitLabToken.Length == 0, "closing the inspector clears the scoped state");
            Console.WriteLine("GitLab Inspector: current checkout consent, exact APIs, one-read token, local triage and stale-origin rejection.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, null);
        }

        void ClickButton(string name)
        {
            var ui = inspector.FindControl<Button>(name)!;
            Require(ui.IsEffectivelyVisible && ui.IsEnabled, name + " visible and enabled");
            ui.BringIntoView();
            Pump(70);
            Click(window, ui);
        }

        static void WaitFor(Func<bool> condition)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(8)) Pump(30);
            Require(condition(), "GitLab inspector command resolved");
            Pump(75);
        }
    }

    private sealed class GitLabSmokeFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("libercode-visual-gitlab-").FullName;
        public GitLabSmokeFolder()
        {
            Run("init", "-q");
            Run("remote", "add", "origin", "git@gitlab.com:demo/view.git");
        }

        public void Run(params string[] args)
        {
            var start = new ProcessStartInfo("git") { UseShellExecute = false, WorkingDirectory = Path, RedirectStandardError = true };
            foreach (var variable in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(variable);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            Require(process.WaitForExit(5_000) && process.ExitCode == 0, "local GitLab fixture created");
        }
        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class GitLabSmokeHttp(bool rateLimited, bool exactReferences, bool honorCooldown) : HttpMessageHandler
    {
        internal List<(HttpMethod Method, string Host, string? Token)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((request.Method, request.RequestUri!.Host, request.Headers.TryGetValues("PRIVATE-TOKEN", out var token) ? token.Single() : null));
            if (rateLimited && (Requests.Count == 3 || honorCooldown && Requests.Count == 9))
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("internal-marker"),
                    RequestMessage = request
                };
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(24));
                return Task.FromResult(limited);
            }
            var phase = honorCooldown ? (Requests.Count - 1) % 3 + 1 : Requests.Count;
            var body = phase switch
            {
                1 => """{"id":8,"path_with_namespace":"demo/view","web_url":"https://gitlab.com/demo/view"}""",
                2 => """
                    [{"project_id":8,"iid":3,"title":"Issue needs triage","state":"opened","web_url":"https://gitlab.com/demo/view/-/issues/3",
                      "assignees":[],"labels":["bug"]}]
                    """,
                3 => """
                    [{"project_id":8,"target_project_id":8,"source_project_id":9,"iid":4,"title":"Already assigned review","state":"opened",
                      "web_url":"https://gitlab.com/demo/view/-/merge_requests/4","assignees":[],"labels":[],
                      "reviewers":[{"username":"fixture-reviewer"}],"draft":false},
                     {"project_id":8,"target_project_id":8,"source_project_id":8,"iid":5,"title":"Same repository review","state":"opened",
                      "web_url":"https://gitlab.com/demo/view/-/merge_requests/5","assignees":[],"labels":[],
                      "reviewers":[{"username":"fixture-reviewer"}],"draft":false}]
                    """,
                _ => throw new InvalidOperationException("Unexpected request.")
            };
            if (exactReferences && Requests.Count is 2 or 3)
            {
                var extra = Requests.Count == 2
                    ? """{"project_id":8,"iid":30,"title":"Longer issue iid","state":"opened","web_url":"https://gitlab.com/demo/view/-/issues/30","assignees":[],"labels":[]}"""
                    : """{"project_id":8,"target_project_id":8,"source_project_id":8,"iid":3,"title":"Exact merge iid","state":"opened","web_url":"https://gitlab.com/demo/view/-/merge_requests/3","assignees":[],"labels":[],"reviewers":[],"draft":false}""";
                body = body.TrimEnd()[..^1] + "," + extra + "]";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
                RequestMessage = request
            });
        }
    }
}
