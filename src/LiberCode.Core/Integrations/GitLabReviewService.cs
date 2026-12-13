using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Integrations;

public enum GitLabReviewKind { Issue, MergeRequest }

public sealed record GitLabReviewItem(GitLabReviewKind Kind, int Number, string Title, string Url,
    IReadOnlyList<string> Labels, IReadOnlyList<string> Assignees, IReadOnlyList<string> Reviewers, bool Draft)
{
    public bool IsCrossRepository { get; init; }
    public bool IsMerged { get; init; }

    public bool NeedsTriage => Kind == GitLabReviewKind.Issue
        ? Assignees.Count == 0 || Labels.Count == 0
        : !IsMerged && !Draft && Reviewers.Count == 0;
}

public sealed record GitLabReviewSnapshot(IReadOnlyList<GitLabReviewItem> Items, bool MayHaveMore)
{
    public GitLabProjectMergeStrategies? MergeStrategies { get; init; }
}

public sealed record GitLabProjectMergeStrategies(bool? Merge, bool? Squash, bool? Rebase);

public sealed record GitLabReviewerCandidate(string Id, string Login, bool IsRequested);
public sealed record GitLabReviewerRoster(IReadOnlyList<GitLabReviewerCandidate> Candidates, bool Truncated);

public sealed record GitLabMergeRequestPermissions(bool? ViewerCanMerge, bool? ViewerCanEditLabels, bool? MaintainerCanModify)
{
    public bool? ViewerCanDeleteBranch { get; init; }
}


public sealed class GitLabCheckout
{
    internal GitLabCheckout(string checkout, string origin, string project) =>
        (Checkout, Origin, Project) = (checkout, origin, project);
    internal string Checkout { get; }
    internal string Origin { get; }
    public string Project { get; }
    public string DisplayEndpoint => "https://gitlab.com/" + Project;
}

public enum GitLabReadFailure { ScopeChanged, InvalidToken, AccessDenied, RateLimited, UnexpectedResponse, Unavailable, AuthenticationRequired }

public sealed class GitLabReadException(GitLabReadFailure failure, TimeSpan? retryAfter = null)
    : IOException("Could not read the selected GitLab project.")
{
    public GitLabReadFailure Failure { get; } = failure;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>Project-scoped, read-only GitLab.com API, with no browser session, shared auth, redirects or pagination handoffs.</summary>
public sealed class GitLabReviewService
{
    private const string Api = "https://gitlab.com/api/v4/projects/";
    private const int PageSize = 20;
    private const string Query = "?state=opened&scope=all&order_by=updated_at&sort=desc&per_page=20&page=1";
    private const int MaxResponse = 2 * 1024 * 1024;
    private static readonly HttpClient Production = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        UseDefaultCredentials = false, AutomaticDecompression = DecompressionMethods.None
    });
    private sealed record MergeScope(GitLabCheckout Checkout, long ProjectId, int Number, bool IsMerged)
    {
        // Private to this exact authenticated result, never serialized as part of a list item.
        public string? Description { get; init; }
    }
    private readonly ConditionalWeakTable<GitLabReviewItem, MergeScope> _authorizedMergeRows = new();
    private readonly HttpClient _client;
    public GitLabReviewService() : this(Production) { }
    internal GitLabReviewService(HttpClient client) => _client = client;

    public static async Task<GitLabCheckout?> IdentifyAsync(string checkout, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(checkout) || !Directory.Exists(checkout)) return null;
        checkout = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        var root = await LocalGitAsync(checkout, ["rev-parse", "--show-toplevel"], token);
        if (root is null || !ProjectWorkspace.PathComparer.Equals(checkout,
                Path.TrimEndingDirectorySeparator(root.Replace('/', Path.DirectorySeparatorChar)))) return null;

        var raw = await LocalGitAsync(checkout, ["config", "--local", "--get-all", "remote.origin.url"], token);
        if (raw is null || ParseProject(raw) is not { } project) return null;
        var effective = await LocalGitAsync(checkout, ["remote", "get-url", "--all", "origin"], token);
        // Never select from multiple origin URLs or follow url.*.insteadOf away from the configured endpoint.
        return raw == effective ? new(checkout, raw, project) : null;
    }

    public static async Task<bool> IsCurrentAsync(GitLabCheckout expected, CancellationToken token) =>
        await IdentifyAsync(expected.Checkout, token) is { } current &&
        current.Origin == expected.Origin && current.Project == expected.Project;

    public async Task<GitLabReviewSnapshot> ReadAsync(GitLabCheckout checkout, string token, CancellationToken ct, bool mergedOnly = false)
    {
        if (!IsAcceptableToken(token)) throw new GitLabReadException(GitLabReadFailure.InvalidToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var read = timeout.Token;
        try
        {
            var target = await GetAsync(checkout, Uri.EscapeDataString(checkout.Project), token, read);
            var project = Number(target, "id");
            if (Text(target, "path_with_namespace") != checkout.Project || Text(target, "web_url") != checkout.DisplayEndpoint ||
                project <= 0)
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);

            var id = project.ToString(CultureInfo.InvariantCulture);
            var issues = mergedOnly ? Array.Empty<GitLabReviewItem>() :
                Decode(checkout, project, await GetAsync(checkout, id + "/issues" + Query, token, read),
                    GitLabReviewKind.Issue).ToArray();
            var mergeQuery = mergedOnly ? Query.Replace("state=opened", "state=merged", StringComparison.Ordinal) : Query;
            var merges = await GetAsync(checkout, id + "/merge_requests" + mergeQuery, token, read);
            Dictionary<int, string>? descriptions = token.Length == 0 ? null : new();
            var rows = issues.Concat(DecodeRows(checkout, project, merges, GitLabReviewKind.MergeRequest, mergedOnly, descriptions)).ToArray();
            if (!await IsCurrentAsync(checkout, read)) throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
            foreach (var item in rows.Where(item => item.Kind == GitLabReviewKind.MergeRequest))
                _authorizedMergeRows.Add(item, new(checkout, project, item.Number, item.IsMerged)
                {
                    Description = descriptions?.GetValueOrDefault(item.Number)
                });
            return new(rows, issues.Length == PageSize || merges.GetArrayLength() == PageSize)
            {
                MergeStrategies = ReadProjectMergeStrategies(target)
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new GitLabReadException(GitLabReadFailure.Unavailable); }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException)
        { throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse); }
    }

    public async Task<GitLabMergeRequestPermissions> ReadMergeRequestPermissionsAsync(
        GitLabCheckout checkout, GitLabReviewItem row, string token, CancellationToken ct)
    {
        if (!IsAcceptableToken(token)) throw new GitLabReadException(GitLabReadFailure.InvalidToken);
        var binding = RequireBoundMergeScope(checkout, row);
        var iid = binding.Number.ToString(CultureInfo.InvariantCulture);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var read = timeout.Token;
        try
        {
            var detail = await ReadBoundMergeDetailAsync(binding, token, read);

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("query", binding.IsMerged
                    ? "query MergeRequestPermissions($fullPath: ID!, $iid: String!) { project(fullPath: $fullPath) { fullPath mergeRequest(iid: $iid) { iid state sourceBranch diffHeadSha userPermissions { adminMergeRequest removeSourceBranch } } } }"
                    : "query MergeRequestPermissions($fullPath: ID!, $iid: String!) { project(fullPath: $fullPath) { fullPath mergeRequest(iid: $iid) { iid userPermissions { adminMergeRequest } } } }");
                json.WritePropertyName("variables");
                json.WriteStartObject();
                json.WriteString("fullPath", checkout.Project);
                json.WriteString("iid", iid);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://gitlab.com/api/graphql");
            request.Content = new ByteArrayContent(buffer.ToArray());
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var graphql = await SendReadAsync(checkout, request, read);
            var errors = Property(graphql, "errors");
            if (errors.ValueKind != JsonValueKind.Undefined &&
                (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0))
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            var project = Property(Property(graphql, "data"), "project");
            var merge = Property(project, "mergeRequest");
            if (Text(project, "fullPath") != checkout.Project || Text(merge, "iid") != iid)
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            if (!await IsCurrentAsync(checkout, read)) throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
            // This lightweight view never reads fork settings or pipeline/bridge jobs.
            bool? mayDelete = null;
            if (binding.IsMerged)
            {
                var restSource = Text(detail, "source_branch");
                var restHead = Text(Property(detail, "diff_refs"), "head_sha") ?? Text(detail, "sha");
                if (Text(merge, "state") == "merged" && restSource is { Length: > 0 } &&
                    restSource == Text(merge, "sourceBranch") &&
                    (restHead is null || restHead == Text(merge, "diffHeadSha")))
                    mayDelete = Boolean(Property(merge, "userPermissions"), "removeSourceBranch");
            }
            return new(Boolean(Property(detail, "user"), "can_merge"),
                Boolean(Property(merge, "userPermissions"), "adminMergeRequest"), MaintainerCanModify: null)
            {
                ViewerCanDeleteBranch = mayDelete
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new GitLabReadException(GitLabReadFailure.Unavailable); }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException)
        { throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse); }
    }

    public async Task<GitLabReviewerRoster> ListMergeRequestReviewerCandidatesAsync(
        GitLabCheckout checkout, GitLabReviewItem row, string token, CancellationToken ct, string? query = null)
    {
        if (!IsAcceptableToken(token)) throw new GitLabReadException(GitLabReadFailure.InvalidToken);
        var binding = RequireBoundMergeScope(checkout, row);
        if (row.IsCrossRepository || binding.IsMerged) throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
        if (query is { Length: > 160 } || query?.Any(char.IsControl) == true)
            throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        var search = query?.Trim() ?? "";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var read = timeout.Token;
        try
        {
            var merge = await ReadBoundMergeDetailAsync(binding, token, read);
            if (Number(merge, "source_project_id") != binding.ProjectId)
                throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
            var reviewers = Property(merge, "reviewers");
            if (reviewers.ValueKind != JsonValueKind.Array || reviewers.GetArrayLength() > 100)
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            var path = Uri.EscapeDataString(checkout.Project) + "/users?per_page=100";
            if (search.Length > 0) path += "&search=" + Uri.EscapeDataString(search);
            var users = await GetAsync(checkout, path, token, read);
            if (users.ValueKind != JsonValueKind.Array || users.GetArrayLength() > 100)
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            if (!await IsCurrentAsync(checkout, read)) throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
            read.ThrowIfCancellationRequested();

            var author = Property(merge, "author");
            var authorId = Number(author, "id");
            var authorLogin = Clean(Text(author, "username"), 72);
            var requested = reviewers.EnumerateArray().Select(user => Number(user, "id")).Where(id => id > 0).ToHashSet();
            var added = new HashSet<long>();
            var result = new List<GitLabReviewerCandidate>();
            if (search.Length == 0)
                foreach (var user in reviewers.EnumerateArray()) Add(user);
            foreach (var user in users.EnumerateArray()) Add(user);
            return new(result, users.GetArrayLength() == 100);

            void Add(JsonElement user)
            {
                var id = Number(user, "id");
                var login = Clean(Text(user, "username"), 72);
                if (id <= 0 || id == authorId || login.Length == 0 || login == authorLogin || !added.Add(id)) return;
                result.Add(new(id.ToString(CultureInfo.InvariantCulture), login, requested.Contains(id)));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new GitLabReadException(GitLabReadFailure.Unavailable); }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException)
        { throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse); }
    }

    public string? SnapshotDescription(GitLabCheckout checkout, GitLabReviewItem row) =>
        BoundMergeScope(checkout, row)?.Description;

    private MergeScope RequireBoundMergeScope(GitLabCheckout checkout, GitLabReviewItem row) =>
        BoundMergeScope(checkout, row) ?? throw new GitLabReadException(GitLabReadFailure.ScopeChanged);

    private MergeScope? BoundMergeScope(GitLabCheckout checkout, GitLabReviewItem row)
    {
        if (row.Kind != GitLabReviewKind.MergeRequest ||
            !_authorizedMergeRows.TryGetValue(row, out var binding) || binding.ProjectId <= 0 || binding.Number <= 0 ||
            !ReferenceEquals(binding.Checkout, checkout) || binding.Number != row.Number || binding.IsMerged != row.IsMerged)
            return null;
        var iid = binding.Number.ToString(CultureInfo.InvariantCulture);
        var expectedUrl = checkout.DisplayEndpoint + "/-/merge_requests/" + iid;
        return row.Url == expectedUrl ? binding : null;
    }

    private async Task<JsonElement> ReadBoundMergeDetailAsync(MergeScope binding, string token, CancellationToken read)
    {
        var iid = binding.Number.ToString(CultureInfo.InvariantCulture);
        var id = binding.ProjectId.ToString(CultureInfo.InvariantCulture);
        var expectedUrl = binding.Checkout.DisplayEndpoint + "/-/merge_requests/" + iid;
        var detail = await GetAsync(binding.Checkout, id + "/merge_requests/" + iid, token, read);
        if (Number(detail, "project_id") != binding.ProjectId || Number(detail, "target_project_id") != binding.ProjectId ||
            Number(detail, "iid") != binding.Number || Text(detail, "web_url") != expectedUrl ||
            Text(detail, "state") != (binding.IsMerged ? "merged" : "opened"))
            throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        return detail;
    }

    private static bool? Boolean(JsonElement value, string name) => Property(value, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private async Task<JsonElement> GetAsync(GitLabCheckout checkout, string suffix, string accessToken, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api + suffix));
        if (accessToken.Length > 0) request.Headers.Add("PRIVATE-TOKEN", accessToken);
        return await SendReadAsync(checkout, request, token);
    }

    private async Task<JsonElement> SendReadAsync(GitLabCheckout checkout, HttpRequestMessage request, CancellationToken token)
    {
        if (!await IsCurrentAsync(checkout, token)) throw new GitLabReadException(GitLabReadFailure.ScopeChanged);
        token.ThrowIfCancellationRequested();
        var endpoint = request.RequestUri!;
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!string.Equals(response.RequestMessage?.RequestUri?.AbsoluteUri, endpoint.AbsoluteUri, StringComparison.Ordinal))
            throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date is { } at ? at - DateTimeOffset.UtcNow : (TimeSpan?)null);
            // Do not relay raw headers or arbitrary upstream response text.
            var bounded = delay is { } remaining && remaining > TimeSpan.Zero && remaining <= TimeSpan.FromDays(1)
                ? remaining : (TimeSpan?)null;
            throw new GitLabReadException(GitLabReadFailure.RateLimited, bounded);
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new GitLabReadException(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => GitLabReadFailure.AuthenticationRequired,
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound => GitLabReadFailure.AccessDenied,
                _ => GitLabReadFailure.UnexpectedResponse
            });

        if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentLength > MaxResponse)
            throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) != 0)
        {
            if (buffer.Length + count > MaxResponse) throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            buffer.Write(chunk, 0, count);
        }
        buffer.Position = 0;
        using var json = await JsonDocument.ParseAsync(buffer, new JsonDocumentOptions { MaxDepth = 32 }, token);
        return json.RootElement.Clone();
    }

    internal static IReadOnlyList<GitLabReviewItem> Decode(GitLabCheckout checkout, long project,
        JsonElement data, GitLabReviewKind kind, bool mergedOnly = false) =>
        DecodeRows(checkout, project, data, kind, mergedOnly, null);

    private static IReadOnlyList<GitLabReviewItem> DecodeRows(GitLabCheckout checkout, long project,
        JsonElement data, GitLabReviewKind kind, bool mergedOnly, Dictionary<int, string>? descriptions)
    {
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > PageSize)
            throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        var rows = new List<GitLabReviewItem>();
        var seen = new HashSet<int>();
        var merge = kind == GitLabReviewKind.MergeRequest;
        var segment = merge ? "merge_requests" : "issues";
        foreach (var row in data.EnumerateArray())
        {
            var iid = Number(row, "iid");
            var url = checkout.DisplayEndpoint + "/-/" + segment + "/" + iid.ToString(CultureInfo.InvariantCulture);
            if (Number(row, "project_id") != project || merge && Number(row, "target_project_id") != project ||
                iid is <= 0 or > int.MaxValue || !seen.Add((int)iid) ||
                Text(row, "state") != (merge && mergedOnly ? "merged" : "opened") || Text(row, "web_url") != url)
                throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            var title = Clean(Text(row, "title"), 280);
            if (title.Length == 0) throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
            var sourceProject = merge ? Number(row, "source_project_id") : 0;
            rows.Add(new(kind, (int)iid, title, url, Strings(row, "labels", null),
                Strings(row, "assignees", "username"), merge ? Strings(row, "reviewers", "username") : [],
                merge && Property(row, "draft").ValueKind == JsonValueKind.True)
            {
                IsMerged = merge && mergedOnly,
                IsCrossRepository = sourceProject > 0 && sourceProject != project
            });
            if (merge && descriptions is not null && BoundedDescription(row) is { } description)
                descriptions.Add((int)iid, description);
        }
        return rows;
    }

    private static string? BoundedDescription(JsonElement row)
    {
        // Suppress malformed or over-budget optional content; never truncate a Markdown block.
        string? source;
        try { source = Text(row, "description"); }
        catch (InvalidOperationException) { return null; }
        if (source is not { Length: > 0 and <= 8192 } || string.IsNullOrWhiteSpace(source) ||
            Encoding.UTF8.GetByteCount(source) > 8192) return null;
        foreach (var rune in source.EnumerateRunes())
            if (rune.Value is not ('\t' or '\r' or '\n') &&
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
                return null;
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        return lines.Length <= 128 && lines.All(line => line.Length <= 2048) ? source : null;
    }

    private static IReadOnlyList<string> Strings(JsonElement element, string property, string? child)
    {
        var list = Property(element, property);
        if (list.ValueKind != JsonValueKind.Array) throw new GitLabReadException(GitLabReadFailure.UnexpectedResponse);
        return list.EnumerateArray().Take(12).Select(item => Clean(child is not null ? Text(item, child) :
            item.ValueKind == JsonValueKind.String ? item.GetString() : null, 72))
            .Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string Clean(string? value, int maximum) => value is null ? "" :
        new string(value.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .Take(maximum).ToArray()).Trim();

    private static JsonElement Property(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item : default;
    private static GitLabProjectMergeStrategies? ReadProjectMergeStrategies(JsonElement project)
    {
        bool? merge = Text(project, "merge_method")?.Trim().ToLowerInvariant() switch
        {
            "merge" => true,
            "rebase_merge" or "ff" => false,
            _ => null
        };
        bool? squash = Text(project, "squash_option")?.Trim().ToLowerInvariant() switch
        {
            "always" or "default_on" or "default_off" => true,
            "never" => false,
            _ => null
        };
        return merge is null && squash is null ? null : new(merge, squash, !merge);
    }

    private static string? Text(JsonElement value, string key) =>
        Property(value, key) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;
    private static long Number(JsonElement value, string key) =>
        Property(value, key) is { ValueKind: JsonValueKind.Number } item && item.TryGetInt64(out var result) ? result : 0;

    private static bool IsAcceptableToken(string token) => token.Length <= 512 &&
        token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static string? ParseProject(string remote)
    {
        string? path = null;
        foreach (var origin in new[] { "https://gitlab.com/", "ssh://git@gitlab.com/", "git@gitlab.com:" })
            if (remote.StartsWith(origin, StringComparison.Ordinal)) { path = remote[origin.Length..]; break; }
        if (path is null || path.Length > 512) return null;
        if (path.EndsWith(".git", StringComparison.Ordinal)) path = path[..^4];
        var parts = path.Split('/');
        return parts is { Length: >= 2 and <= 16 } && parts.All(part => part is { Length: > 0 and <= 96 } &&
            part is not ("." or ".." or "-") && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            ? path : null;
    }

    private static async Task<string?> LocalGitAsync(string checkout, IReadOnlyList<string> args, CancellationToken caller)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(caller);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var ct = timeout.Token;
            ct.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo("git")
            { WorkingDirectory = checkout, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            try
            {
                process.StandardInput.Close();
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
                var chars = new char[4097];
                var size = await process.StandardOutput.ReadBlockAsync(chars.AsMemory(), ct);
                if (size >= chars.Length) return null;
                await process.WaitForExitAsync(ct);
                await errors;
                var value = new string(chars, 0, size).TrimEnd('\r', '\n');
                return process.ExitCode == 0 && value.Length > 0 && !value.Any(char.IsControl) ? value : null;
            }
            finally
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
}
