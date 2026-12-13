using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitLabReviewServiceTests
{
    private const string Project = "team/sub/project";
    private const string Remote = "https://gitlab.com/" + Project + ".git";
    private const string Website = "https://gitlab.com/" + Project;
    private const string ProjectBody = """{"id":312,"path_with_namespace":"team/sub/project","web_url":"https://gitlab.com/team/sub/project"}""";
    private const string Issue = """
        {"project_id":312,"iid":3,"state":"opened","title":"Needs routing","web_url":"https://gitlab.com/team/sub/project/-/issues/3",
         "assignees":[],"labels":["bug"],"description":"Never include me","author":{"avatar_url":"https://external.invalid/track"}}
        """;
    private const string Merge = """
        {"project_id":312,"target_project_id":312,"source_project_id":44,"iid":6,"state":"opened","title":"Draft from fork",
         "web_url":"https://gitlab.com/team/sub/project/-/merge_requests/6","draft":true,"labels":[],"assignees":[],"reviewers":[]}
        """;

    [Theory]
    [InlineData("https://gitlab.com/team/sub/project.git", "team/sub/project")]
    [InlineData("git@gitlab.com:team/sub/project.git", "team/sub/project")]
    [InlineData("ssh://git@gitlab.com/team/sub/project.git", "team/sub/project")]
    [InlineData("https://gitlab.example.invalid/team/project", null)]
    [InlineData("https://gitlab.com:443/team/project", null)]
    [InlineData("https://gitlab.com.evil.invalid/team/project", null)]
    [InlineData("https://gitlab.com@evil.invalid/team/project", null)]
    [InlineData("https://token@gitlab.com/team/project", null)]
    [InlineData("https://gitlab.com/team/%2fproject", null)]
    [InlineData("https://gitlab.com/team/../project", null)]
    [InlineData("https://gitlab.com/team/project?token=fake", null)]
    [InlineData("https://gitlab.com/team/project\r\nhttps://gitlab.com/team/other", null)]
    public void RestrictsRepoRouteToCanonicalDotComPaths(string remote, string? project) =>
        Assert.Equal(project, GitLabReviewService.ParseProject(remote));

    [Theory]
    [InlineData("ff", "never", false, false, true)]
    [InlineData("rebase_merge", "default_on", false, true, true)]
    [InlineData("merge", "always", true, true, false)]
    [InlineData(" MERGE ", "default_off", true, true, false)]
    [InlineData("unknown", "never", null, false, null)]
    [InlineData(null, null, null, null, null)]
    public async Task ProjectMergeStrategiesAreReadFromTheAlreadyVerifiedProject(string? method, string? squash,
        bool? expectedMerge, bool? expectedSquash, bool? expectedRebase)
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        var project = ProjectBody[..^1] +
            (method is null ? "" : ",\"merge_method\":" + JsonSerializer.Serialize(method)) +
            (squash is null ? "" : ",\"squash_option\":" + JsonSerializer.Serialize(squash)) + "}";
        using var transport = new MockTransport((index, _) => index switch
        {
            0 => Json(project),
            1 or 2 => Json("[]"),
            _ => throw new InvalidOperationException("No extra reads follow the normal project list.")
        });
        using var http = new HttpClient(transport);
        var snapshot = await new GitLabReviewService(http).ReadAsync(checkout, "glpat-merge-strategy-inert", default);
        var property = typeof(GitLabReviewSnapshot).GetProperty("MergeStrategies");
        Assert.True(property is not null, "the authorized project snapshot retains its merge strategies");
        var strategies = property!.GetValue(snapshot);
        if (expectedMerge is null && expectedSquash is null && expectedRebase is null)
            Assert.Null(strategies);
        else
        {
            Assert.NotNull(strategies);
            Assert.Equal(expectedMerge, (bool?)strategies.GetType().GetProperty("Merge")!.GetValue(strategies));
            Assert.Equal(expectedSquash, (bool?)strategies.GetType().GetProperty("Squash")!.GetValue(strategies));
            Assert.Equal(expectedRebase, (bool?)strategies.GetType().GetProperty("Rebase")!.GetValue(strategies));
        }
        Assert.Equal(3, transport.Sent.Count);
        Assert.All(transport.Sent, call => Assert.Equal(HttpMethod.Get, call.Method));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("octo cat", false)]
    [InlineData(null, true)]
    public async Task ReadsOnlyScopedReviewerRosterAndServerSearch(string? query, bool switchOrigin)
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, call) =>
        {
            switch (index)
            {
                case 0: return Json(ProjectBody);
                case 1: return Json("[]");
                case 2: return Json("[" + Merge.Replace("\"source_project_id\":44", "\"source_project_id\":312") + "]");
                case 3:
                    Assert.Equal("https://gitlab.com/api/v4/projects/312/merge_requests/6", call.RequestUri!.AbsoluteUri);
                    if (switchOrigin) git.Run("remote", "set-url", "origin", "https://gitlab.com/team/other.git");
                    var detail = """
                        {"project_id":312,"target_project_id":312,"source_project_id":312,"iid":6,"state":"opened",
                         "web_url":"https://gitlab.com/team/sub/project/-/merge_requests/6",
                         "author":{"id":1,"username":"author"},"reviewers":[{"id":5,"username":"octocat"}]}
                        """;
                    return Json(query is null ? detail :
                        detail.Replace("}]}", """},{"id":42,"username":"unrelated"}]}""", StringComparison.Ordinal));
                case 4:
                    Assert.Equal("https://gitlab.com/api/v4/projects/team%2Fsub%2Fproject/users?per_page=100" +
                        (query is null ? "" : "&search=octo%20cat"), call.RequestUri!.AbsoluteUri);
                    return Json(query is null ? """
                        [{"id":1,"username":"author"},{"id":5,"username":"octocat"},{"id":9,"username":"hubot"}]
                        """ : """[{"id":5,"username":"octocat"}]""");
                default: throw new InvalidOperationException("No extra requests follow the selected roster.");
            }
        });
        using var http = new HttpClient(transport);
        var service = new GitLabReviewService(http);
        var snapshot = await service.ReadAsync(checkout, "glpat-list-fixture", default);
        var item = Assert.Single(snapshot.Items);
        var method = typeof(GitLabReviewService).GetMethod("ListMergeRequestReviewerCandidatesAsync");
        Assert.True(method is not null, "the selected MR supports a scoped read-only reviewer roster");
        Task Read(GitLabReviewItem row) => (Task)method!.Invoke(service,
            [checkout, row, "glpat-roster-fixture", CancellationToken.None, query])!;
        var forged = await Assert.ThrowsAsync<GitLabReadException>(() => Read(item with { }));
        Assert.Equal(GitLabReadFailure.ScopeChanged, forged.Failure);
        Assert.Equal(3, transport.Sent.Count);
        if (switchOrigin)
        {
            var changed = await Assert.ThrowsAsync<GitLabReadException>(() => Read(item));
            Assert.Equal(GitLabReadFailure.ScopeChanged, changed.Failure);
            Assert.Equal(4, transport.Sent.Count);
            return;
        }
        var pending = Read(item);
        await pending;
        var result = pending.GetType().GetProperty("Result")!.GetValue(pending)!;
        Assert.Equal(false, result.GetType().GetProperty("Truncated")!.GetValue(result));
        var raw = (System.Collections.IEnumerable)result.GetType().GetProperty("Candidates")!.GetValue(result)!;
        var actual = raw.Cast<object>().Select(entry =>
        {
            var type = entry.GetType();
            return ((string)type.GetProperty("Id")!.GetValue(entry)!, (string)type.GetProperty("Login")!.GetValue(entry)!,
                (bool)type.GetProperty("IsRequested")!.GetValue(entry)!);
        }).ToArray();
        Assert.Equal(query is null ? new[] { ("5", "octocat", true), ("9", "hubot", false) } : [("5", "octocat", true)], actual);
        Assert.Equal(5, transport.Sent.Count);
        Assert.All(transport.Sent, call => Assert.Equal(HttpMethod.Get, call.Method));
        Assert.All(transport.Sent.Skip(3), call => Assert.Equal("glpat-roster-fixture", call.Token));
    }

    [Theory]
    [InlineData("authorized")]
    [InlineData("anonymous")]
    [InlineData("object")]
    [InlineData("line")]
    [InlineData("lines")]
    [InlineData("bytes")]
    [InlineData("format")]
    public async Task DescriptionBelongsOnlyToTheExactAuthenticatedMergeRow(string variant)
    {
        const string soft = "first line\nsecond line";
        var field = variant switch
        {
            "object" => "{}",
            "line" => JsonSerializer.Serialize(new string('a', 2049)),
            "lines" => JsonSerializer.Serialize(string.Join('\n', Enumerable.Repeat("a", 129))),
            "bytes" => JsonSerializer.Serialize(string.Join('\n', Enumerable.Repeat(new string('界', 1000), 3))),
            "format" => JsonSerializer.Serialize("a\u202eb"),
            _ => JsonSerializer.Serialize(soft)
        };
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        var other = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, _) => index switch
        {
            0 => Json(ProjectBody),
            1 => Json("[" + Issue + "]"),
            2 => Json("[" + Merge[..^1] + ",\"description\":" + field + "}]"),
            _ => throw new InvalidOperationException("Accessing the list snapshot must never fetch a detail.")
        });
        using var http = new HttpClient(transport);
        var service = new GitLabReviewService(http);
        var list = await service.ReadAsync(checkout, variant == "anonymous" ? "" : "glpat-fixture", default);
        var row = Assert.Single(list.Items, item => item.Kind == GitLabReviewKind.MergeRequest);
        var issue = Assert.Single(list.Items, item => item.Kind == GitLabReviewKind.Issue);
        var method = typeof(GitLabReviewService).GetMethod("SnapshotDescription");
        Assert.NotNull(method);
        string? Read(GitLabCheckout owner, GitLabReviewItem item) => (string?)method.Invoke(service, [owner, item]);
        Assert.Equal(variant == "authorized" ? soft : null, Read(checkout, row));
        Assert.Null(Read(checkout, issue));
        Assert.Null(Read(checkout, row with { }));
        Assert.Null(Read(other, row));
        Assert.DoesNotContain("first line", row.ToString());
        Assert.Equal(3, transport.Sent.Count);
    }

    [Fact]
    public async Task ProjectIdentityIsVerifiedBeforeExactGetOnlyIssuesAndIncomingMergeRequests()
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, _) => index switch
        {
            0 => Json(ProjectBody),
            1 => Json("[" + Issue + "]"),
            _ => Json("[" + Merge + "]")
        });
        using var http = new HttpClient(transport);
        var snapshot = await new GitLabReviewService(http).ReadAsync(checkout, "glpat-synthetic-token", default);
        Assert.Equal(Website, checkout.DisplayEndpoint);
        Assert.Collection(snapshot.Items,
            item => { Assert.True(item.NeedsTriage); Assert.Equal("bug", Assert.Single(item.Labels)); Assert.Equal("Needs routing", item.Title); },
            item => { Assert.False(item.NeedsTriage); Assert.True(item.Draft); Assert.Equal("Draft from fork", item.Title); });
        Assert.False(snapshot.MayHaveMore);
        Assert.Equal(3, transport.Sent.Count);
        Assert.All(transport.Sent, call =>
        {
            Assert.Equal(HttpMethod.Get, call.Method);
            Assert.Equal("gitlab.com", call.Uri.Host);
            Assert.Equal("https", call.Uri.Scheme);
            Assert.Equal("glpat-synthetic-token", call.Token);
            Assert.Null(call.Cookie);
            Assert.Null(call.Authorization);
            Assert.DoesNotContain("glpat-", call.Uri.AbsoluteUri);
        });
        Assert.Equal("https://gitlab.com/api/v4/projects/team%2Fsub%2Fproject", transport.Sent[0].Uri.AbsoluteUri);
        Assert.StartsWith("/api/v4/projects/312/issues?state=opened", transport.Sent[1].Uri.PathAndQuery);
        Assert.StartsWith("/api/v4/projects/312/merge_requests?state=opened", transport.Sent[2].Uri.PathAndQuery);
    }

    [Theory]
    [InlineData("other-project")]
    [InlineData("foreign-issue")]
    [InlineData("external-link")]
    [InlineData("foreign-merge-target")]
    [InlineData("redirect")]
    [InlineData("oversized")]
    public async Task NeverPublishesRowsFromRedirectsOrWrongProject(string scenario)
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, _) => scenario switch
        {
            "redirect" => new(HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("https://external.invalid/private") }
            },
            "oversized" => Json(new string('x', 2 * 1024 * 1024 + 1)),
            "other-project" => Json(ProjectBody.Replace("project", "other", StringComparison.Ordinal)),
            _ when index == 0 => Json(ProjectBody),
            "foreign-issue" when index == 1 => Json("[" + Issue.Replace("\"project_id\":312", "\"project_id\":700", StringComparison.Ordinal) + "]"),
            "external-link" when index == 1 => Json("[" + Issue.Replace("gitlab.com", "external.invalid", StringComparison.Ordinal) + "]"),
            _ when index == 1 => Json("[" + Issue + "]"),
            "foreign-merge-target" => Json("[" + Merge.Replace("\"target_project_id\":312", "\"target_project_id\":700", StringComparison.Ordinal) + "]"),
            _ => Json("[]")
        });
        using var http = new HttpClient(transport);
        var error = await Assert.ThrowsAsync<GitLabReadException>(() => new GitLabReviewService(http).ReadAsync(checkout, "fake-token", default));
        Assert.Equal(GitLabReadFailure.UnexpectedResponse, error.Failure);
        Assert.All(transport.Sent, call => Assert.Equal("gitlab.com", call.Uri.Host));
        if (scenario is "redirect" or "other-project" or "oversized") Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task AThirdEndpointAuthenticationFailureDoesNotPublishPartialRows()
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, _) => index switch
        {
            0 => Json(ProjectBody),
            1 => Json("[" + Issue + "]"),
            _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("private-authentication-details")
            }
        });
        using var http = new HttpClient(transport);
        var denied = await Assert.ThrowsAsync<GitLabReadException>(() =>
            new GitLabReviewService(http).ReadAsync(checkout, "one-off-inert-token", default));
        Assert.Equal("AuthenticationRequired", denied.Failure.ToString());
        Assert.DoesNotContain("private-authentication", denied.Message, StringComparison.Ordinal);
        Assert.Equal(3, transport.Sent.Count);
    }

    [Fact]
    public async Task AThirdEndpointRateLimitReportsRetryDelayWithoutPartialRows()
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, _) =>
        {
            if (index == 0) return Json(ProjectBody);
            if (index == 1) return Json("[" + Issue + "]");
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("internal-marker-that-must-not-be-displayed")
            };
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(24));
            return limited;
        });
        using var http = new HttpClient(transport);
        var error = await Assert.ThrowsAsync<GitLabReadException>(() =>
            new GitLabReviewService(http).ReadAsync(checkout, "fake-token", default));
        Assert.Equal(GitLabReadFailure.RateLimited, error.Failure);
        var delay = error.GetType().GetProperty("RetryAfter")?.GetValue(error);
        Assert.True(delay is TimeSpan limit && limit == TimeSpan.FromSeconds(24),
            "The typed rate limit retains the bounded server retry delay.");
        Assert.DoesNotContain("internal-marker", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, transport.Sent.Count);
    }

    [Fact]
    public async Task ChangedOriginInvalidatesExistingConsentAndNoCredentialFollowsIt()
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((_, _) =>
        {
            git.Run("remote", "set-url", "origin", "https://gitlab.com/team/different.git");
            return Json(ProjectBody);
        });
        using var http = new HttpClient(transport);
        var service = new GitLabReviewService(http);
        Assert.Equal(GitLabReadFailure.ScopeChanged,
            (await Assert.ThrowsAsync<GitLabReadException>(() => service.ReadAsync(checkout, "old-only", default))).Failure);
        Assert.Single(transport.Sent);
        Assert.Equal(GitLabReadFailure.ScopeChanged,
            (await Assert.ThrowsAsync<GitLabReadException>(() => service.ReadAsync(checkout, "old-only", default))).Failure);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public async Task RejectsAmbiguousAndRewrittenOriginAndUnboundNestedPath()
    {
        using var git = new TestGit(Remote);
        var nested = Directory.CreateDirectory(Path.Combine(git.Root, "not-the-checkout")).FullName;
        Assert.Null(await GitLabReviewService.IdentifyAsync(nested, default));
        git.Run("config", "--local", "--add", "remote.origin.url", "https://gitlab.com/team/other.git");
        Assert.Null(await GitLabReviewService.IdentifyAsync(git.Root, default));
        git.Run("config", "--local", "--unset-all", "remote.origin.url");
        git.Run("config", "--local", "--add", "remote.origin.url", Remote);
        git.Run("config", "--local", "url.https://external.invalid/.insteadOf", "https://gitlab.com/");
        Assert.Null(await GitLabReviewService.IdentifyAsync(git.Root, default));
    }

    [Fact]
    public async Task SelectedMergePermissionsAreSeparateAndNeverReadForkOrPipeline()
    {
        using var git = new TestGit(Remote);
        var checkout = Assert.IsType<GitLabCheckout>(await GitLabReviewService.IdentifyAsync(git.Root, default));
        using var transport = new MockTransport((index, request) => index switch
        {
            0 => Json(ProjectBody),
            1 => Json("[]"),
            2 => Json("[" + Merge.Replace("\"source_project_id\":44", "\"source_project_id\":312", StringComparison.Ordinal) + "]"),
            3 => ReadDetail(request),
            4 => ReadLabelPermission(request),
            _ => throw new InvalidOperationException("Details must not issue a fork or pipeline request.")
        });
        using var http = new HttpClient(transport);
        var service = new GitLabReviewService(http);
        var row = Assert.Single((await service.ReadAsync(checkout, "glpat-list-inert", default)).Items);
        Assert.Equal(3, transport.Sent.Count);
        var method = typeof(GitLabReviewService).GetMethod("ReadMergeRequestPermissionsAsync",
            [typeof(GitLabCheckout), typeof(GitLabReviewItem), typeof(string), typeof(CancellationToken)]);
        Assert.NotNull(method);
        var task = Assert.IsAssignableFrom<Task>(method.Invoke(service, [checkout, row, "glpat-detail-inert", CancellationToken.None]));
        await task;
        var data = task.GetType().GetProperty("Result")!.GetValue(task)!;
        Assert.True(data.GetType().GetProperty("ViewerCanMerge")!.GetValue(data) is false);
        Assert.True(data.GetType().GetProperty("ViewerCanEditLabels")!.GetValue(data) is true);
        Assert.Null(data.GetType().GetProperty("MaintainerCanModify")!.GetValue(data));
        Assert.Equal(5, transport.Sent.Count);
        await Assert.ThrowsAsync<GitLabReadException>(async () =>
            await Assert.IsAssignableFrom<Task>(method.Invoke(service,
                [checkout, row with { Number = 99, Url = Website + "/-/merge_requests/99" }, "glpat-never-send", CancellationToken.None])));
        Assert.Equal(5, transport.Sent.Count);
        Assert.Equal("glpat-detail-inert", transport.Sent[3].Token);
        Assert.Equal("Bearer glpat-detail-inert", transport.Sent[4].Authorization);
        Assert.All(transport.Sent.Skip(3), call =>
        {
            Assert.Equal("gitlab.com", call.Uri.Host);
            Assert.Null(call.Cookie);
            Assert.DoesNotContain("glpat-", call.Uri.AbsoluteUri, StringComparison.Ordinal);
        });

        static HttpResponseMessage ReadDetail(HttpRequestMessage request)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/v4/projects/312/merge_requests/6", request.RequestUri!.AbsolutePath);
            return Json("""
                {"project_id":312,"target_project_id":312,"source_project_id":312,"iid":6,"state":"opened",
                 "web_url":"https://gitlab.com/team/sub/project/-/merge_requests/6","user":{"can_merge":false},
                 "head_pipeline":{"id":31,"project_id":312,"status":"success"},"allow_collaboration":null}
                """);
        }

        static HttpResponseMessage ReadLabelPermission(HttpRequestMessage request)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/graphql", request.RequestUri!.AbsolutePath);
            using var document = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var query = document.RootElement.GetProperty("query").GetString()!;
            Assert.StartsWith("query ", query);
            Assert.Contains("adminMergeRequest", query, StringComparison.Ordinal);
            Assert.DoesNotContain("pipeline", query, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("fork", query, StringComparison.OrdinalIgnoreCase);
            var variables = document.RootElement.GetProperty("variables");
            Assert.Equal(Project, variables.GetProperty("fullPath").GetString());
            Assert.Equal("6", variables.GetProperty("iid").GetString());
            return Json("""
                {"data":{"project":{"fullPath":"team/sub/project","mergeRequest":{"iid":"6","userPermissions":{"adminMergeRequest":true}}}}}
                """);
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed record Capture(Uri Uri, HttpMethod Method, string? Token, string? Cookie, string? Authorization);

    private sealed class MockTransport(Func<int, HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Capture> Sent { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Sent.Add(new(request.RequestUri!, request.Method,
                request.Headers.TryGetValues("PRIVATE-TOKEN", out var secret) ? secret.Single() : null,
                request.Headers.TryGetValues("Cookie", out var cookie) ? cookie.Single() : null, request.Headers.Authorization?.ToString()));
            var result = respond(Sent.Count - 1, request);
            result.RequestMessage = request;
            return Task.FromResult(result);
        }
    }

    private sealed class TestGit : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("libercode-gitlab-review-").FullName;
        public TestGit(string remote)
        {
            Run("init", "-q");
            Run("remote", "add", "origin", remote);
        }

        public void Run(params string[] cmd)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = Root, UseShellExecute = false, RedirectStandardError = true };
            foreach (var variable in info.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(variable);
            foreach (var arg in cmd) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            Assert.True(process.WaitForExit(5_000) && process.ExitCode == 0, process.StandardError.ReadToEnd());
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
