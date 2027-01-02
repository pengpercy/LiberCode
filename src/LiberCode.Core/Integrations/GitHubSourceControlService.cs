using LiberCode.Core.Projects;
using LiberCode.Core.Git;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Integrations;

public sealed record PullRequestSummary(int Number, string Title, string State, string Url, string HeadRefName);
public sealed record PullRequestCheckItem(string Name, string Status, string Conclusion)
{
    // Only the passive, currently observed native label can be qualified.
    // Keep the raw check evidence and offline representation unchanged.
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => QualifiedDisplayName ?? Name;
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? QualifiedDisplayName { get; init; }
}
public sealed record PullRequestReviewVerdict(string Reviewer, bool Approved, DateTimeOffset SubmittedAt);
public sealed record PullRequestBodyReview(string Id, string Body, DateTimeOffset SubmittedAt);
public sealed record PullRequestCommentItem(string Author, string Body, DateTimeOffset? CreatedAt)
{
    // A local navigation hint on a live observation, not extra offline history.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? IssueCommentUrl { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? ActivityObservationId { get; init; }
    // An inert review-event presentation, never part of the ordinary Comments
    // collection or any draft/action evidence.
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ActivityReviewState { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActivityReview => ActivityReviewState is not null;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActivityApproval => ActivityReviewState == "APPROVED";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActivityChangeRequest => ActivityReviewState == "CHANGES_REQUESTED";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsActivityReviewComment => ActivityReviewState == "COMMENTED";
    [System.Text.Json.Serialization.JsonIgnore]
    public string ActivityCommentMarkdown => IsActivityReview ? "" : Body;
}
public sealed record PullRequestDetail(
    int Number,
    string Title,
    string State,
    string Url,
    string Repository,
    string HeadRefName,
    string BaseRefName,
    string Author,
    int Additions,
    int Deletions,
    int ChangedFiles,
    string Body,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<string>? Reviewers = null,
    IReadOnlyList<string>? Labels = null,
    IReadOnlyList<PullRequestCheckItem>? Checks = null,
    IReadOnlyList<PullRequestCommentItem>? Comments = null)
{
    public string? HeadObject { get; init; }
    // Draft state belongs only to a live provider observation, not offline rows.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? ObservedDraft { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PullRequestReviewVerdict>? ReviewVerdicts { get; init; }
    // This richer content belongs only to the verified live inspector
    // observation; do not widen the persisted offline list.
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PullRequestBodyReview>? BodyReviewFindings { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PullRequestCommentItem>? ActivityReviews { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PullRequestActivityEvent>? ActivityTimeline { get; internal init; }
    public string? HeadRepository { get; init; }
    // Only the validated repository route of the live GitHub observation may mint targets.
    [System.Text.Json.Serialization.JsonIgnore]
    public Uri? IssueReferenceRepository { get; internal init; }
    internal bool HasObservedOpenState { get; init; }
    // Passive display evidence: unlike State, a missing provider state
    // cannot default to observed OPEN. Never serialized or publicly settable.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsObservedOpenForDisplay => HasObservedOpenState;
}
public sealed record IssueSummary(int Number, string Title, string State, string Url);

public sealed class GitHubLocalPullRequestBranch
{
    internal GitHubLocalPullRequestBranch(string checkout, string repository, int number, string branch, string headObject) =>
        (Checkout, Repository, Number, Branch, HeadObject) = (checkout, repository, number, branch, headObject);
    public string Checkout { get; }
    public string Repository { get; }
    public int Number { get; }
    public string Branch { get; }
    public string HeadObject { get; }
}

/// <summary>
/// Zero-reflection GitHub CLI (gh) integration for Pull Requests & Issues.
/// </summary>
public sealed partial class GitHubSourceControlService(ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    private readonly ConditionalWeakTable<PullRequestDetail, GitHubLocalPullRequestBranch> _boundLocalPullRequests = new();
    private static readonly Regex FetchRemoteLine = new(@"^(\S+)\s+(.+?)\s+\(fetch\)(?:\s+\[[^\]]+\])?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string GhResolvedPattern = @"^remote\..*\.gh-resolved$";
    private static readonly Regex GhResolvedLine = new(@"^remote\.(.+)\.gh-resolved\s+(\S+)$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private const string NoFetchRepository = "未配置可用于读取 GitHub 数据的拉取仓库。";
    private const string AmbiguousFetchRepository = "无法唯一确认 GitHub 拉取仓库。请配置默认仓库后重试。";
    private const string GitHubTimeout = "GitHub CLI 请求超时。";
    private const string GitHubNetworkUnavailable = "GitHub 网络连接不可用。";
    private const string UnknownFetchRepository = "无法读取 Git 拉取仓库配置。";
    private sealed record FetchRepository(string Remote, string Host, string Name);

    public async Task<IReadOnlyList<PullRequestSummary>> ListOpenPullRequestsAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenPullRequestsAsync(workingDirectory, ct)).Items;

    public async Task<IReadOnlyList<IssueSummary>> ListOpenIssuesAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenIssuesAsync(workingDirectory, ct)).Items;

    public async Task<(IReadOnlyList<PullRequestSummary> Items, string? Error)> GetOpenPullRequestsAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        var (repo, targetError) = await ResolveReadOnlyRepositoryAsync(workingDirectory, ct);
        if (targetError is not null) return ([], targetError);
        string[] args = ["pr", "list", "--state", "open", "--json", "number,title,state,url,headRefName", "--limit", "20"];
        var (stdout, error) = await RunGhAsync(workingDirectory, repo is null ? args : [.. args, "--repo", repo], ct);
        return (error is null ? ParsePullRequestsJson(stdout) : [], error);
    }

    public async Task<(IReadOnlyList<PullRequestDetail> Items, string? Error)> GetRecentPullRequestsAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        var (items, error, _) = await GetRecentPullRequestSnapshotAsync(workingDirectory, ct);
        return (items, error);
    }

    public async Task<(IReadOnlyList<PullRequestDetail> Items, string? Error, string? VerifiedRepository)> GetRecentPullRequestSnapshotAsync(
        string workingDirectory, CancellationToken ct = default, bool includeShippingEvidence = false,
        bool includeLocalCheckoutEvidence = false, bool includeReviewVerdicts = false, bool includeActivityTimeline = false)
    {
        var (repo, targetError) = await ResolveReadOnlyRepositoryAsync(workingDirectory, ct);
        if (targetError is not null) return ([], targetError, null);
        var before = includeLocalCheckoutEvidence && repo is not null && !_machine.IsRemote
            ? await ObserveLocalPullRequestScopeAsync(workingDirectory, ct) : null;
        string[] args =
        [
            "pr", "list", "--state", "all",
            "--json", "number,title,state,url,headRefName,baseRefName,author,additions,deletions,changedFiles,body,updatedAt,reviewRequests,labels,statusCheckRollup,comments",
            "--limit", "20"
        ];
        if (includeShippingEvidence || includeLocalCheckoutEvidence) args[5] += ",headRefOid,headRepository,headRepositoryOwner";
        if (includeLocalCheckoutEvidence && repo is not null) args[5] += ",isDraft";
        if (includeReviewVerdicts && repo is not null) args[5] += ",reviews";
        var requestTimeline = includeActivityTimeline && includeReviewVerdicts && before is { } timelineScope &&
            string.Equals(repo, timelineScope.Repository, StringComparison.OrdinalIgnoreCase);
        if (requestTimeline) args[5] += ",createdAt,mergedAt,closedAt,commits";
        var (stdout, error) = await RunGhAsync(workingDirectory, repo is null ? args : [.. args, "--repo", repo], ct,
            boundedLocalTimeline: requestTimeline);
        // For a recognized temporary transport failure, the locally resolved
        // repository still establishes the scope of the read-only offline list.
        // Authentication, authorization and ambiguous routing never do.
        if (error is not null)
            return ([], error, error is GitHubTimeout or GitHubNetworkUnavailable ? repo : null);
        var repoDisplay = repo is not null && repo.Contains('/') ? string.Join('/', repo.Split('/').TakeLast(2)) : "";
        var exactLocalObservation = before is { } scope && string.Equals(repo, scope.Repository, StringComparison.OrdinalIgnoreCase) &&
            await ObserveLocalPullRequestScopeAsync(workingDirectory, ct) is { } after &&
            _machine.SamePath(scope.Checkout, after.Checkout) && string.Equals(scope.Repository, after.Repository, StringComparison.OrdinalIgnoreCase);
        // An explicit repository for the list is not proof that this checkout
        // still belongs to it when the reply arrives. Existing ordinary list,
        // review verdicts, draft and branch evidence keep their contracts.
        // The passive transient event projection requires the same successful
        // local before/after observation as the existing checkout evidence.
        var rows = ParseObservedPullRequestDetailsJson(stdout, repoDisplay, repo, includeReviewVerdicts && exactLocalObservation, requestTimeline && exactLocalObservation);
        if (exactLocalObservation && before is { } boundScope)
        {
            foreach (var group in rows.GroupBy(row => row.Number))
                if (group.Take(2).ToArray() is [var selected] &&
                    CreateLocalPullRequestEvidence(selected, boundScope.Checkout, boundScope.Repository) is { } evidence)
                    _boundLocalPullRequests.Add(selected, evidence);
        }
        return (rows, null, repo);
    }

    public bool HasBoundLocalPullRequestBranch(PullRequestDetail selected) =>
        _boundLocalPullRequests.TryGetValue(selected, out _);

    public async Task<GitHubLocalPullRequestBranch?> ReadBoundLocalPullRequestBranchAsync(
        string workingDirectory, PullRequestDetail selected, CancellationToken ct)
    {
        if (!_boundLocalPullRequests.TryGetValue(selected, out var bound) ||
            await ObserveLocalPullRequestScopeAsync(workingDirectory, ct) is not { } current ||
            !_machine.SamePath(current.Checkout, bound.Checkout) ||
            !string.Equals(current.Repository, bound.Repository, StringComparison.OrdinalIgnoreCase)) return null;
        ct.ThrowIfCancellationRequested();
        return bound;
    }

    private async Task<(string Checkout, string Repository)?> ObserveLocalPullRequestScopeAsync(
        string workingDirectory, CancellationToken ct)
    {
        if (_machine.IsRemote || await new GitWorkspaceService(_machine).GetRepositoryRootAsync(workingDirectory, ct) is not { } root)
            return null;
        var (repo, error) = await ResolveReadOnlyRepositoryAsync(root, ct, bindFetchIdentity: true);
        return error is null && repo is not null ? (root, repo) : null;
    }

    private static GitHubLocalPullRequestBranch? CreateLocalPullRequestEvidence(
        PullRequestDetail selected, string checkout, string repository)
    {
        if (repository.Split('/') is not [var host, var owner, var name] ||
            !string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            selected.Number <= 0 || !selected.HasObservedOpenState ||
            selected.HeadRefName.Length is 0 or > 512 || selected.HeadRefName.Any(char.IsControl) ||
            selected.HeadObject is not { Length: 40 or 64 } objectId || !objectId.All(char.IsAsciiHexDigit)) return null;
        var fullName = $"{owner}/{name}";
        var expectedUrl = $"https://{host}/{fullName}/pull/{selected.Number.ToString(CultureInfo.InvariantCulture)}";
        if (!string.Equals(selected.HeadRepository, fullName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(selected.Url, expectedUrl, StringComparison.OrdinalIgnoreCase)) return null;
        return new(checkout, repository, selected.Number, selected.HeadRefName, objectId.ToLowerInvariant());
    }

    internal static IReadOnlyList<PullRequestReviewVerdict>? ReadReviewVerdicts(JsonElement reviews)
    {
        if (reviews.ValueKind != JsonValueKind.Array || reviews.GetArrayLength() > 1000) return null;
        var order = new List<string>();
        var latest = new Dictionary<string, (string Reviewer, bool? Approved, DateTimeOffset At)>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in reviews.EnumerateArray())
        {
            var outcome = Value(item, "state")?.Trim().Replace('_', '-').ToLowerInvariant();
            if (outcome is not ("approved" or "changes-requested" or "dismissed") ||
                !DateTimeOffset.TryParse(Value(item, "submittedAt"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) continue;
            var login = Value(Property(item, "author"), "login");
            var validLogin = login is { Length: > 0 and <= 80 } &&
                login.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '[' or ']');
            var id = Value(item, "id");
            if (!validLogin && (id is not { Length: > 0 and <= 128 } || id.Any(char.IsControl))) continue;
            var key = validLogin ? "login:" + login : "id:" + id;
            if (latest.TryGetValue(key, out var previous))
            {
                if (previous.At > at) continue;
            }
            else order.Add(key);
            latest[key] = (validLogin ? login! : "", outcome == "dismissed" ? null : outcome == "approved", at);
        }
        return order.Select(key => latest[key]).Where(value => value.Approved.HasValue)
            .Select(value => new PullRequestReviewVerdict(value.Reviewer, value.Approved == true, value.At)).ToArray();
    }

    private static IReadOnlyList<PullRequestBodyReview>? ReadBodyReviewFindings(JsonElement reviews)
    {
        const int maxFindings = 8;
        if (reviews.ValueKind != JsonValueKind.Array || reviews.GetArrayLength() > 1000) return null;
        var findings = new List<PullRequestBodyReview>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in reviews.EnumerateArray())
        {
            if (!string.Equals(Value(item, "state"), "CHANGES_REQUESTED", StringComparison.OrdinalIgnoreCase) ||
                Property(item, "path").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
                Property(item, "line").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
                Property(item, "originalLine").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
                !DateTimeOffset.TryParse(Value(item, "submittedAt"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var submitted) ||
                Value(item, "id") is not { Length: > 0 and <= 128 } id || id.Any(char.IsControl) ||
                Value(item, "body") is not { Length: > 0 and <= 4096 } body || string.IsNullOrWhiteSpace(body))
                continue;
            if (!seen.Add(id) || findings.Count == maxFindings) return null; // do not silently omit a review
            var normalized = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            normalized = string.Concat(normalized.Select(character =>
                char.GetUnicodeCategory(character) == UnicodeCategory.Format ||
                char.IsControl(character) && character is not ('\n' or '\t') ? '\uFFFD' : character));
            findings.Add(new(id, normalized, submitted));
        }
        return findings.Count == 0 ? null : findings;
    }

    private static IReadOnlyList<PullRequestCommentItem>? ReadActivityReviews(JsonElement pr)
    {
        try { return ReadActivityReviewsCore(pr); }
        catch (InvalidOperationException) { return null; } // malformed escaped string
    }

    private static IReadOnlyList<PullRequestCommentItem>? ReadActivityReviewsCore(JsonElement pr, bool allowEmpty = false)
    {
        const int maximumRows = 256, maximumBody = 4096, maximumText = 64 * 1024;
        if (!UniqueActivityProperties(pr) ||
            Property(pr, "reviews") is not { ValueKind: JsonValueKind.Array } reviews ||
            reviews.GetArrayLength() > maximumRows ||
            Property(pr, "comments") is not { ValueKind: JsonValueKind.Array } comments ||
            comments.GetArrayLength() > maximumRows) return null;

        // Admission needs a complete bounded roster of exact IDs. Do not
        // fabricate or deduplicate a transient event when the payload is
        // ambiguous, including collisions with the ordinary comments.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var comment in comments.EnumerateArray())
            if (!UniqueActivityProperties(comment) || !TryActivityId(comment, ids) ||
                !TryActivityTime(Value(comment, "createdAt"), out _)) return null;
        var rows = new List<PullRequestCommentItem>();
        var text = 0;
        try
        {
            foreach (var review in reviews.EnumerateArray())
            {
                if (!UniqueActivityProperties(review) || !TryActivityId(review, ids) ||
                    !TryActivityTime(Value(review, "submittedAt"), out var submitted) ||
                    Value(review, "state") is not ("APPROVED" or "CHANGES_REQUESTED" or "COMMENTED" or "DISMISSED") ||
                    Property(review, "isMinimized").ValueKind is not
                        (JsonValueKind.Undefined or JsonValueKind.False or JsonValueKind.True)) return null;

                var state = Value(review, "state")!;
                var bodyProperty = Property(review, "body");
                if (bodyProperty.ValueKind != JsonValueKind.String ||
                    Value(review, "body") is not { Length: <= maximumBody } body ||
                    !IsLiteralActivityText(body, multiline: true)) return null;
                var author = Property(review, "author");
                string login;
                if (author.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) login = "GitHub";
                else if (UniqueActivityProperties(author) &&
                    Value(author, "login") is { Length: > 0 and <= 80 } name &&
                    name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '[' or ']'))
                    login = name;
                else return null;

                text += body.Length + login.Length;
                if (text > maximumText) return null;
                // A known dismissed review is omitted from this passive view,
                // but only after all ordinary ID/time/body/author/budget checks.
                // It cannot invalidate otherwise complete valid review events.
                if (Property(review, "isMinimized").ValueKind == JsonValueKind.True ||
                    state == "DISMISSED" || state == "COMMENTED" && string.IsNullOrWhiteSpace(body)) continue;
                rows.Add(new(login, string.IsNullOrWhiteSpace(body) ? "" : body, submitted)
                {
                    ActivityReviewState = state, ActivityObservationId = Value(review, "id")
                });
            }
        }
        catch (InvalidOperationException) { return null; } // malformed escaped string
        return rows.Count == 0 && !allowEmpty ? null : rows.AsReadOnly();
    }

    private static bool UniqueActivityProperties(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
            if (names.Count >= 128 || !names.Add(property.Name)) return false;
        return true;
    }

    private static bool TryActivityId(JsonElement item, HashSet<string> ids) =>
        Value(item, "id") is { Length: > 0 and <= 128 } id &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '+' or '/' or '=') &&
        ids.Add(id);

    private static bool TryActivityTime(string? value, out DateTimeOffset parsed)
    {
        parsed = default;
        // GitHub's observed RFC3339 timestamp: explicit zone, not a local
        // time or a culture/date-only approximation.
        if (value is not { Length: >= 20 and <= 35 } || value[10] != 'T' ||
            !(value.EndsWith('Z') || value.Length >= 25 &&
                value[^6] is '+' or '-' && value[^3] == ':')) return false;
        return value.EndsWith('Z')
            ? DateTimeOffset.TryParseExact(value,
                ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed)
            : DateTimeOffset.TryParseExact(value,
                ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
    }

    private static bool IsLiteralActivityText(string value, bool multiline)
    {
        for (var offset = 0; offset < value.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(value.AsSpan(offset), out var rune, out var consumed) !=
                System.Buffers.OperationStatus.Done) return false;
            var category = System.Text.Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format ||
                category == UnicodeCategory.Control && !(multiline && rune.Value is '\r' or '\n' or '\t'))
                return false;
            offset += consumed;
        }
        return true;
    }

    private static Uri? ResolveIssueReferenceRepository(string? route, string repository, int number, string advertisedUrl)
    {
        if (route is not { Length: > 0 and <= 512 } || number <= 0 || advertisedUrl.Length > 1024 ||
            !IsRepositoryName(repository)) return null;
        var separator = route.IndexOf('/');
        if (separator <= 0 || !route.AsSpan(separator + 1).Equals(repository, StringComparison.OrdinalIgnoreCase))
            return null;
        var host = route[..separator];
        if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.EndsWith('.') ||
            host.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-'))) return null;
        // Compare the original spelling: escapes, dot segments, userinfo,
        // ports and trailing data must not normalize into this repository.
        var baseUrl = $"https://{host}/{repository}";
        var advertised = baseUrl + "/pull/" + number.ToString(CultureInfo.InvariantCulture);
        return string.Equals(advertised, advertisedUrl, StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(baseUrl + "/", UriKind.Absolute, out var home) ? home : null;
    }

    internal static IReadOnlyList<PullRequestDetail> ParsePullRequestDetailsJson(string json, string fallbackRepo) =>
        ParseObservedPullRequestDetailsJson(json, fallbackRepo, verifiedGitHubRepository: null);

    private static IReadOnlyList<PullRequestDetail> ParseObservedPullRequestDetailsJson(string json, string fallbackRepo,
        string? verifiedGitHubRepository, bool includeActivityReviews = false, bool includeActivityTimeline = false)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            var items = new List<PullRequestDetail>();
            foreach (var pr in doc.RootElement.EnumerateArray())
            {
                var number = pr.TryGetProperty("number", out var numEl) && numEl.TryGetInt32(out var n) ? n : 0;
                var title = Value(pr, "title") ?? "";
                var state = Value(pr, "state") ?? "OPEN";
                var url = Value(pr, "url") ?? "";
                var head = Value(pr, "headRefName") ?? "";
                var @base = Value(pr, "baseRefName") ?? "main";
                var author = Value(Property(pr, "author"), "login") ?? "";
                var additions = pr.TryGetProperty("additions", out var addEl) && addEl.TryGetInt32(out var a) ? a : 0;
                var deletions = pr.TryGetProperty("deletions", out var delEl) && delEl.TryGetInt32(out var d) ? d : 0;
                var changedFiles = pr.TryGetProperty("changedFiles", out var cfEl) && cfEl.TryGetInt32(out var cf) ? cf : 0;
                var body = Value(pr, "body") ?? "";
                DateTimeOffset? updatedAt = Value(pr, "updatedAt") is { } ts && DateTimeOffset.TryParse(ts, out var parsed) ? parsed : null;
                var repo = fallbackRepo;
                if (string.IsNullOrEmpty(repo) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    var segs = uri.AbsolutePath.Trim('/').Split('/');
                    if (segs.Length >= 2) repo = $"{segs[0]}/{segs[1]}";
                }

                var reviewers = new List<string>();
                if (Property(pr, "reviewRequests") is { ValueKind: JsonValueKind.Array } rrArr)
                {
                    foreach (var rr in rrArr.EnumerateArray())
                    {
                        var login = Value(rr, "login") ?? Value(rr, "name");
                        if (!string.IsNullOrWhiteSpace(login)) reviewers.Add(login);
                    }
                }

                var labels = ReadLabels(Property(pr, "labels"));

                var checks = new List<PullRequestCheckItem>();
                if (Property(pr, "statusCheckRollup") is { ValueKind: JsonValueKind.Array } chkArr)
                {
                    // Very large observations keep their existing raw labels.
                    // Bound the additional display-only metadata, not the
                    // original check collection, status or order.
                    var workflows = chkArr.GetArrayLength() <= 256 ? new List<string?>() : null;
                    foreach (var chk in chkArr.EnumerateArray())
                    {
                        var explicitName = Value(chk, "name");
                        var name = explicitName ?? Value(chk, "context") ?? "Check";
                        var st = Value(chk, "status") ?? Value(chk, "state") ?? "";
                        var conc = Value(chk, "conclusion") ?? "";
                        checks.Add(new PullRequestCheckItem(name, st, conc));
                        workflows?.Add(ReadCheckDisplayWorkflow(chk, explicitName));
                    }
                    if (workflows is not null) QualifyDuplicateCheckDisplayNames(checks, workflows);
                }

                var comments = new List<PullRequestCommentItem>();
                if (Property(pr, "comments") is { ValueKind: JsonValueKind.Array } cmtArr)
                {
                    var anchorPrefix = number > 0 && IsRepositoryName(repo) &&
                        url == $"https://github.com/{repo}/pull/{number.ToString(CultureInfo.InvariantCulture)}"
                        ? url + "#issuecomment-" : null;
                    var seenCommentIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var cmt in cmtArr.EnumerateArray())
                    {
                        if (cmt.ValueKind != JsonValueKind.Object) continue;
                        // Only a provider's exact comment identity can suppress a copy.
                        // Do not collapse distinct replies with matching author, text or time.
                        var commentId = Value(cmt, "id");
                        if (!string.IsNullOrWhiteSpace(commentId) && !seenCommentIds.Add(commentId)) continue;
                        var cAuthor = Value(Property(cmt, "author"), "login") ?? "GitHub";
                        var cBody = Value(cmt, "body") ?? "";
                        DateTimeOffset? cTime = Value(cmt, "createdAt") is { } cts && DateTimeOffset.TryParse(cts, out var cp) ? cp : null;
                        // Match the original spelling, without URI normalization turning dot
                        // segments, escaped digits or a different authority into this PR.
                        var address = Value(cmt, "url");
                        var anchored = anchorPrefix is not null && address is not null &&
                            address.StartsWith(anchorPrefix, StringComparison.Ordinal) &&
                            address.Length > anchorPrefix.Length && address[anchorPrefix.Length] != '0' &&
                            ulong.TryParse(address.AsSpan(anchorPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
                            address.AsSpan(anchorPrefix.Length).IndexOfAnyExceptInRange('0', '9') < 0;
                        comments.Add(new PullRequestCommentItem(cAuthor, cBody, cTime)
                        {
                            IssueCommentUrl = anchored ? address : null
                        });
                    }
                }

                var source = Property(pr, "headRepository");
                var owner = Value(Property(pr, "headRepositoryOwner"), "login");
                var sourceName = Value(source, "name");
                var sourceRepo = Value(source, "nameWithOwner") ??
                    (owner is null || sourceName is null ? null : $"{owner}/{sourceName}");
                items.Add(new PullRequestDetail(number, title, state, url, repo, head, @base, author,
                    additions, deletions, changedFiles, body, updatedAt, reviewers, labels, checks, comments)
                {
                    IssueReferenceRepository = ResolveIssueReferenceRepository(verifiedGitHubRepository, repo, number, url),
                    HasObservedOpenState = string.Equals(Value(pr, "state"), "OPEN", StringComparison.OrdinalIgnoreCase),
                    ObservedDraft = string.Equals(Value(pr, "state"), "OPEN", StringComparison.OrdinalIgnoreCase)
                        ? Property(pr, "isDraft").ValueKind switch
                        {
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            _ => (bool?)null
                        }
                        : null,
                    ReviewVerdicts = ReadReviewVerdicts(Property(pr, "reviews")),
                    BodyReviewFindings = ReadBodyReviewFindings(Property(pr, "reviews")),
                    // Only this already-opted-in, verified live list may supply
                    // display events. The ordinary comments and action evidence
                    // remain exactly as they were.
                    ActivityReviews = includeActivityReviews &&
                        ResolveIssueReferenceRepository(verifiedGitHubRepository, repo, number, url) is not null
                        ? ReadActivityReviews(pr) : null,
                    ActivityTimeline = includeActivityTimeline &&
                        ResolveIssueReferenceRepository(verifiedGitHubRepository, repo, number, url) is not null
                        ? ReadActivityTimeline(pr, comments) : null,
                    HeadObject = Value(pr, "baseRefName") is { Length: > 0 } ? Value(pr, "headRefOid") : null,
                    HeadRepository = sourceRepo is not null && IsRepositoryName(sourceRepo) ? sourceRepo : null
                });
            }
            return items;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<(IReadOnlyList<IssueSummary> Items, string? Error)> GetOpenIssuesAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        var (repo, targetError) = await ResolveReadOnlyRepositoryAsync(workingDirectory, ct);
        if (targetError is not null) return ([], targetError);
        string[] args = ["issue", "list", "--state", "open", "--json", "number,title,state,url", "--limit", "20"];
        var (stdout, error) = await RunGhAsync(workingDirectory, repo is null ? args : [.. args, "--repo", repo], ct);
        return (error is null ? ParseIssuesJson(stdout) : [], error);
    }

    public async Task<bool> IsBoundConversationIssueAsync(string checkout, ConversationIssueLink issue, CancellationToken ct)
    {
        var (repo, error) = await ResolveReadOnlyRepositoryAsync(checkout, ct, bindFetchIdentity: true);
        return error is null && string.Equals(repo, issue.Repository, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<(ConversationIssueDetail? Detail, string? Error)> ReadBoundConversationIssueAsync(
        string checkout, ConversationIssueLink issue, CancellationToken ct)
    {
        if (!Uri.TryCreate(issue.Url, UriKind.Absolute, out var url) ||
            !ConversationIssueLink.TryParse(url, out var canonical) || canonical != issue ||
            !await IsBoundConversationIssueAsync(checkout, issue, ct))
            return (null, "议题不属于当前仓库。");
        var (json, error) = await RunGhAsync(checkout,
            ["issue", "view", issue.Key, "--repo", issue.Repository, "--json", "number,title,state,body,url"], ct);
        if (error is not null) return (null, error);
        if (json.Length > 512 * 1024) return (null, "无法读取议题详情。");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var row = doc.RootElement;
            if (row.ValueKind == JsonValueKind.Object &&
                row.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number &&
                number.TryGetInt32(out var parsedNumber) && parsedNumber == issue.Number &&
                Uri.TryCreate(Read("url"), UriKind.Absolute, out var returned) &&
                ConversationIssueLink.TryParse(returned, out var identity) && identity == issue)
                return (new(Read("title"), Read("state"), Read("body")), null);

            string Read(string field) => row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "" : "";
        }
        catch (JsonException) { }
        return (null, "无法读取议题详情。");
    }

    public async Task<PullRequestCommentItem?> ReadBoundPullRequestIssueCommentAsync(string checkout, string repository,
        int number, string pullRequestUrl, string anchor, CancellationToken ct)
    {
        const string publicHost = "github.com/";
        if (_machine.IsRemote || number <= 0 || !repository.StartsWith(publicHost, StringComparison.Ordinal) ||
            !IsRepositoryName(repository[publicHost.Length..]) ||
            pullRequestUrl != $"https://{repository}/pull/{number.ToString(CultureInfo.InvariantCulture)}" ||
            !IsExactCommentAnchor(pullRequestUrl, anchor)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        var token = budget.Token;
        var expected = repository;

        try
        {
            if (!await OwnsRepositoryAsync()) return null;
            var result = await _machine.RunBoundedLocalUtf8Async(checkout, "gh",
                ["pr", "view", number.ToString(CultureInfo.InvariantCulture), "--repo", expected, "--json", "number,url,comments"],
                512 * 1024, 32 * 1024, token,
                new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1" });
            if (result.ExitCode != 0) return null;
            using var parsed = JsonDocument.Parse(result.StdOut);
            var root = parsed.RootElement;
            if (Property(root, "number") is not { ValueKind: JsonValueKind.Number } reported ||
                !reported.TryGetInt32(out var reportedNumber) || reportedNumber != number ||
                Value(root, "url") != pullRequestUrl ||
                Property(root, "comments") is not { ValueKind: JsonValueKind.Array } comments || comments.GetArrayLength() > 200)
                return null;
            PullRequestCommentItem? match = null;
            foreach (var comment in comments.EnumerateArray())
            {
                if (Value(comment, "url") != anchor) continue;
                if (match is not null) return null; // Duplicate provider anchors are ambiguous.
                DateTimeOffset? created = DateTimeOffset.TryParse(Value(comment, "createdAt"),
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime) ? parsedTime : null;
                match = new(Value(Property(comment, "author"), "login") ?? "GitHub", Value(comment, "body") ?? "", created)
                {
                    IssueCommentUrl = anchor
                };
            }
            return match is not null && await OwnsRepositoryAsync() ? match : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or
            System.Text.DecoderFallbackException or System.Text.EncoderFallbackException or
            System.ComponentModel.Win32Exception) { return null; }

        async Task<bool> OwnsRepositoryAsync()
        {
            var (actual, error) = await ResolveReadOnlyRepositoryAsync(checkout, token, bindFetchIdentity: true, boundedLocal: true);
            return error is null && string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsExactCommentAnchor(string baseUrl, string anchor)
    {
        var prefix = baseUrl + "#issuecomment-";
        if (!anchor.StartsWith(prefix, StringComparison.Ordinal) || anchor.Length == prefix.Length) return false;
        var digits = anchor.AsSpan(prefix.Length);
        return digits.Length <= 20 && digits[0] != '0' && digits.IndexOfAnyExceptInRange('0', '9') < 0 &&
            ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private async Task<(string? Repository, string? Error)> ResolveReadOnlyRepositoryAsync(string workingDirectory,
        CancellationToken ct, bool bindFetchIdentity = false, bool boundedLocal = false)
    {
        // An explicit gh repository overrides discovery in the local Git checkout.
        if (!_machine.IsRemote && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GH_REPO")))
            return (null, null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var result = await ReadGitAsync(["remote", "-v"]);
            if (result.ExitCode != 0) return (null, UnknownFetchRepository);
            var unsupported = new SortedSet<string>(StringComparer.Ordinal);
            var unsupportedCount = 0;
            var fetchCount = 0;
            var candidates = new List<FetchRepository>();
            foreach (var line in result.StdOut.Split('\n'))
            {
                var match = FetchRemoteLine.Match(line.Trim());
                if (!match.Success) continue;
                fetchCount++;
                if (ParseRemoteMetadata(match.Groups[2].Value) is not { } uri) continue;
                var host = uri.Host.ToLowerInvariant().TrimEnd('.');
                if (KnownNonGitHubProvider(host) is { } other)
                {
                    unsupported.Add(other);
                    unsupportedCount++;
                    continue;
                }

                var name = uri.AbsolutePath.Trim('/');
                if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                if (!IsRepositoryName(name)) continue;
                if (host == "ssh.github.com" && uri.Scheme == "ssh") host = "github.com";
                candidates.Add(new(match.Groups[1].Value, host, name));
            }
            if (candidates.Count == 0)
                return (null, unsupportedCount > 0 && unsupportedCount == fetchCount
                    ? $"当前仓库的托管平台暂不支持读取拉取请求或 Issue（{string.Join("、", unsupported)}）。"
                    : NoFetchRepository);

            // Do not pin a guessed public host over a user-configured Enterprise host.
            var hostHint = _machine.IsRemote ? null : Environment.GetEnvironmentVariable("GH_HOST")?.Trim().TrimEnd('.');
            var explicitHost = false;
            if (!string.IsNullOrEmpty(hostHint))
            {
                var matching = candidates.Where(remote => remote.Host.Equals(hostHint, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matching.Count != 0)
                {
                    candidates = matching;
                    explicitHost = true;
                }
                else if (candidates.Count == 1 && candidates[0].Host != "github.com") return (null, null);
                else return (null, candidates.Count == 1 ? NoFetchRepository : AmbiguousFetchRepository);
            }
            // An explicit gh marker can identify even a sole Enterprise fetch
            // candidate. Only defer to gh after checking for that marker.
            var config = await ReadGitAsync(["config", "--get-regexp", GhResolvedPattern]);
            if (config.ExitCode is not (0 or 1)) return (null, UnknownFetchRepository);
            var defaults = config.StdOut.Split('\n').Select(line => GhResolvedLine.Match(line.Trim()))
                .Where(match => match.Success && candidates.Any(remote => remote.Remote == match.Groups[1].Value)).ToArray();
            if (defaults.Length > 1) return (null, AmbiguousFetchRepository);
            if (defaults is [var mark])
            {
                var selected = candidates.Where(remote => remote.Remote == mark.Groups[1].Value).ToArray();
                if (!SameFetchRepository(selected)) return (null, AmbiguousFetchRepository);
                var target = mark.Groups[2].Value;
                // A CLI preference can select a remote for discovery, but it
                // cannot authorize a conversation link to a different repository.
                if (bindFetchIdentity || target == "base") target = selected[0].Name;
                if (!IsRepositoryName(target)) return (null, AmbiguousFetchRepository);
                if (IsQualifiedHostingName(selected[0].Host)) return ($"{selected[0].Host}/{target}", null);
                return SameFetchRepository(candidates) ? (null, null) : (null, AmbiguousFetchRepository);
            }

            var score = candidates.Max(remote => RemotePriority(remote.Remote));
            var preferred = candidates.Where(remote => RemotePriority(remote.Remote) == score).ToArray();
            if (!SameFetchRepository(preferred)) return (null, AmbiguousFetchRepository);
            var selectedRemote = preferred[0];
            if (selectedRemote.Host == "github.com" || explicitHost && IsQualifiedHostingName(selectedRemote.Host))
                return ($"{selectedRemote.Host}/{selectedRemote.Name}", null);
            // Enterprise/SSH alias resolution remains gh's responsibility only
            // when all eligible remotes identify the same repository. Do not
            // send an inferred custom hostname to gh based on remote priority.
            return SameFetchRepository(candidates) ? (null, null) : (null, AmbiguousFetchRepository);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, UnknownFetchRepository); }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { return (null, UnknownFetchRepository); }

        Task<(int ExitCode, string StdOut, string StdErr)> ReadGitAsync(IReadOnlyList<string> arguments) => boundedLocal
            ? _machine.RunBoundedLocalUtf8Async(workingDirectory, "git", arguments, 64 * 1024, 16 * 1024, timeout.Token)
            : _machine.RunAsync(workingDirectory, "git", arguments, timeout.Token);
    }

    private static int RemotePriority(string name) => name.ToLowerInvariant() switch
    {
        "upstream" => 3,
        "github" => 2,
        "origin" => 1,
        _ => 0
    };

    private static bool IsQualifiedHostingName(string host) =>
        host.Contains('.') && Uri.CheckHostName(host) == UriHostNameType.Dns;

    private static bool SameFetchRepository(IReadOnlyList<FetchRepository> remotes) =>
        remotes.Count > 0 && remotes.All(remote => remote.Host == remotes[0].Host &&
            remote.Name.Equals(remotes[0].Name, StringComparison.OrdinalIgnoreCase));

    // This URI is only a host/repository metadata shape, never a Git/SSH invocation.
    internal static Uri? ParseRemoteMetadata(string remote)
    {
        if (remote.StartsWith('-')) return null;
        if (remote.Any(char.IsWhiteSpace) || remote.Contains('\\')) return null;
        var colon = remote.IndexOf(':');
        // Git SCP syntax: git@host:owner/repo. A colon following an initial
        // path component (or a Windows drive letter) is not a network remote.
        if (colon > 1 && !remote.Contains("://", StringComparison.Ordinal) &&
            !remote.AsSpan(0, colon).Contains('/'))
            remote = $"ssh://{remote[..colon]}/{remote[(colon + 1)..]}";
        return Uri.TryCreate(remote, UriKind.Absolute, out var uri) && uri.Host.Length > 0 &&
            (uri.Scheme is "http" or "https" or "ssh" or "git") ? uri : null;
    }

    private static string? KnownNonGitHubProvider(string host) => host switch
    {
        "gitlab.com" or "altssh.gitlab.com" => "GitLab",
        "bitbucket.org" or "altssh.bitbucket.org" => "Bitbucket",
        "dev.azure.com" or "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" => "Azure DevOps",
        "codeberg.org" => "Codeberg",
        "gitee.com" => "Gitee",
        _ when host.EndsWith(".visualstudio.com", StringComparison.Ordinal) => "Azure DevOps",
        _ => null
    };

    public static IReadOnlyList<PullRequestSummary> ParsePullRequestsJson(string json)
    {
        var list = new List<PullRequestSummary>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(new PullRequestSummary(
                    item.TryGetProperty("number", out var n) ? n.GetInt32() : 0,
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    item.TryGetProperty("headRefName", out var b) ? b.GetString() ?? "" : ""));
            }
        }
        catch (JsonException) { }
        return list;
    }

    public static IReadOnlyList<IssueSummary> ParseIssuesJson(string json)
    {
        var list = new List<IssueSummary>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(new IssueSummary(
                    item.TryGetProperty("number", out var n) ? n.GetInt32() : 0,
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : ""));
            }
        }
        catch (JsonException) { }
        return list;
    }

    public async Task<bool> HasMergedHeadAsync(string directory, string branch, string head, CancellationToken token)
    {
        if (head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit)) return false;
        var remotes = await _machine.RunAsync(directory, "git", ["remote"], token);
        if (remotes.ExitCode != 0) return false;
        var names = remotes.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var primary = names.Contains("origin", StringComparer.Ordinal) ? "origin" : names.FirstOrDefault();
        if (primary is null || await RemoteRepositoryAsync(directory, primary, false, token) is not { } project) return false;

        var settings = await _machine.RunAsync(directory, "git",
            ["config", "--get-regexp", @"^(branch\..*\.(remote|pushremote)|remote\.pushdefault)$"], token);
        if (settings.ExitCode is not (0 or 1)) return false;
        string? Config(string key) => settings.StdOut.Split('\n', StringSplitOptions.TrimEntries)
            .LastOrDefault(line => line.StartsWith(key + " ", StringComparison.Ordinal))?[(key.Length + 1)..].TrimStart();
        var pushRemote = Config($"branch.{branch}.pushremote") ?? Config("remote.pushdefault") ??
            Config($"branch.{branch}.remote") ?? primary;
        if (!names.Contains(pushRemote, StringComparer.Ordinal) ||
            await RemoteRepositoryAsync(directory, pushRemote, true, token) is not { } source ||
            !string.Equals(project.Host, source.Host, StringComparison.OrdinalIgnoreCase)) return false;

        var sourceInfo = await ReadRepositoryAsync(directory, source.Host, source.Name, token);
        if (sourceInfo is null) return false;
        var targets = new[] { project.Name, sourceInfo.Name, sourceInfo.Parent };
        foreach (var target in targets.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var repository = string.Equals(target, sourceInfo.Name, StringComparison.OrdinalIgnoreCase)
                ? sourceInfo : await ReadRepositoryAsync(directory, source.Host, target, token);
            if (repository is null || repository.DefaultBranch == branch) continue;
            var (prs, error) = await RunGhAsync(directory, ["pr", "list", "--repo", $"{source.Host}/{repository.Name}",
                "--state", "merged", "--head", branch, "--base", repository.DefaultBranch, "--limit", "100", "--json",
                "state,headRefName,headRefOid,baseRefName,headRepository,headRepositoryOwner"], token);
            try
            {
                if (error is not null || !MatchMergedHead(prs, sourceInfo.Name, repository.DefaultBranch, branch, head)) continue;
            }
            catch (JsonException) { continue; }

            // The hosted default branch is a moving selector. A matching PR
            // against the old base is not evidence for a newly selected base.
            // Do not substitute another candidate after observing drift.
            var confirmed = await ReadRepositoryAsync(directory, source.Host, repository.Name, token);
            return confirmed is not null && confirmed.DefaultBranch == repository.DefaultBranch;
        }
        return false;
    }

    public async Task<(IReadOnlyList<PullRequestDetail> Items, string? Repository)> GetCurrentBranchPullRequestsAsync(
        string directory, string remote, string branch, bool defaultBranch, CancellationToken token)
    {
        if (_machine.IsRemote || await RemoteRepositoryAsync(directory, remote, false, token) is not { } fetch)
            return ([], null);
        var host = fetch.Host.Equals("ssh.github.com", StringComparison.OrdinalIgnoreCase) ? "github.com" : fetch.Host;
        var expectedRepo = $"{host}/{fetch.Name}";
        var (repository, error) = await ResolveReadOnlyRepositoryAsync(directory, token, bindFetchIdentity: true);
        if (error is not null || !string.Equals(repository, expectedRepo, StringComparison.OrdinalIgnoreCase))
            return ([], null);

        var (json, listError) = await RunGhAsync(directory, ["pr", "list", "--repo", expectedRepo, "--head", branch,
            "--state", "all", "--json", "number,title,state,url,headRefName,baseRefName,headRefOid,headRepository,headRepositoryOwner,updatedAt",
            "--limit", "20"], token);
        if (listError is not null || await RemoteRepositoryAsync(directory, remote, false, token) is not { } latestFetch ||
            !string.Equals(fetch.Host, latestFetch.Host, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(fetch.Name, latestFetch.Name, StringComparison.OrdinalIgnoreCase))
            return ([], null);
        var (confirmed, routeError) = await ResolveReadOnlyRepositoryAsync(directory, token, bindFetchIdentity: true);
        if (routeError is not null || !string.Equals(confirmed, expectedRepo, StringComparison.OrdinalIgnoreCase))
            return ([], null);
        var items = ParsePullRequestDetailsJson(json, fetch.Name);
        var matches = items.Where(pr => pr.Number > 0 && pr.HeadRefName == branch && (!defaultBranch || pr.State == "OPEN") &&
                string.Equals(pr.HeadRepository, fetch.Name, StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(pr.Url, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps &&
                url.IsDefaultPort && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
                string.Equals(url.Host, host, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(url.AbsolutePath, $"/{fetch.Name}/pull/{pr.Number}", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(pr => pr.State == "OPEN").ThenByDescending(pr => pr.Number).ToArray();
        // An empty projection is not necessarily an empty answer: the parser
        // tolerates malformed output, and rows for another repository are filtered.
        return (matches, matches.Length > 0 || ConfirmedEmptyBranchResponse(json) ? expectedRepo : null);
    }

    internal static bool ConfirmedEmptyBranchResponse(string json)
    {
        if (json.Length > 1024) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException) { return false; }
    }

    // Local Git metadata only. Never rerun the hosting query on a draft click.
    public async Task<bool> MatchesBranchFetchRepositoryAsync(string directory, string remote,
        string expected, CancellationToken token)
    {
        if (_machine.IsRemote || await RemoteRepositoryAsync(directory, remote, false, token) is not { } fetch)
            return false;
        var host = fetch.Host.Equals("ssh.github.com", StringComparison.OrdinalIgnoreCase) ? "github.com" : fetch.Host;
        if (!string.Equals($"{host}/{fetch.Name}", expected, StringComparison.OrdinalIgnoreCase)) return false;
        var (current, error) = await ResolveReadOnlyRepositoryAsync(directory, token, bindFetchIdentity: true);
        return error is null && string.Equals(current, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns only evidence from the actual fetch repository for the observed default.</summary>
    public async Task<string?> FindMergedShippingTipAsync(string directory, string remote, string resolvedRepository,
        string branch, string defaultBranch, IReadOnlyList<PullRequestDetail> prs, CancellationToken token)
    {
        if (branch == defaultBranch || _machine.IsRemote ||
            await RemoteRepositoryAsync(directory, remote, false, token) is not { } fetch)
            return null;
        var host = fetch.Host.Equals("ssh.github.com", StringComparison.OrdinalIgnoreCase) ? "github.com" : fetch.Host;
        if (!string.Equals($"{host}/{fetch.Name}", resolvedRepository, StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var pr in prs)
        {
            if (pr.State != "MERGED" || pr.HeadRefName != branch || pr.BaseRefName != defaultBranch ||
                !string.Equals(pr.HeadRepository, fetch.Name, StringComparison.OrdinalIgnoreCase) ||
                pr.HeadObject is not { Length: 40 or 64 } oid || !oid.All(char.IsAsciiHexDigit) ||
                !Uri.TryCreate(pr.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(url.Host, host, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(url.AbsolutePath, $"/{fetch.Name}/pull/{pr.Number}", StringComparison.OrdinalIgnoreCase))
                continue;
            return oid;
        }
        return null;
    }

    private async Task<(string Host, string Name)?> RemoteRepositoryAsync(string directory, string remote, bool push,
        CancellationToken token)
    {
        var args = push ? new[] { "remote", "get-url", "--push", "--", remote } : ["remote", "get-url", "--", remote];
        var result = await _machine.RunAsync(directory, "git", args, token);
        if (result.ExitCode != 0) return null;
        if (ParseRemoteMetadata(result.StdOut.Trim()) is not { } uri) return null;
        var name = uri.AbsolutePath.Trim('/');
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return uri.Host.Length > 0 && IsRepositoryName(name) ? (uri.Host, name) : null;
    }

    private sealed record RepositoryInfo(string Name, string DefaultBranch, string? Parent);

    private async Task<RepositoryInfo?> ReadRepositoryAsync(string directory, string host, string name, CancellationToken token)
    {
        var (json, error) = await RunGhAsync(directory, ["repo", "view", $"{host}/{name}",
            "--json", "nameWithOwner,defaultBranchRef,parent"], token);
        if (error is not null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var repo = doc.RootElement;
            if (Value(repo, "nameWithOwner") is not { } full || !IsRepositoryName(full) ||
                !string.Equals(full, name, StringComparison.OrdinalIgnoreCase) ||
                Value(Property(repo, "defaultBranchRef"), "name") is not { Length: > 0 } branch) return null;
            var parent = Property(repo, "parent");
            var parentName = $"{Value(Property(parent, "owner"), "login")}/{Value(parent, "name")}";
            return new(full, branch, IsRepositoryName(parentName) ? parentName : null);
        }
        catch (JsonException) { return null; }
    }

    private static bool IsRepositoryName(string name)
    {
        var parts = name.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length > 0 && part is not ("." or "..") &&
            part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'));
    }

    internal static bool MatchMergedHead(string json, string repo, string baseBranch, string branch, string head)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
        return doc.RootElement.EnumerateArray().Any(pr =>
        {
            var source = Property(pr, "headRepository");
            var owner = Value(Property(pr, "headRepositoryOwner"), "login");
            var name = Value(source, "name");
            var full = Value(source, "nameWithOwner") ?? (owner is null || name is null ? null : $"{owner}/{name}");
            return Value(pr, "state") == "MERGED" && Value(pr, "baseRefName") == baseBranch &&
                Value(pr, "headRefName") == branch && string.Equals(Value(pr, "headRefOid"), head, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(full, repo, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static IReadOnlyList<string>? ReadLabels(JsonElement value)
    {
        // Only a completely observed array describes known label membership.
        // An omitted or malformed entry cannot prove a label is absent.
        if (value.ValueKind != JsonValueKind.Array) return null;
        var labels = new List<string>();
        foreach (var entry in value.EnumerateArray())
        {
            var name = Value(entry, "name");
            if (string.IsNullOrWhiteSpace(name)) return null;
            labels.Add(name);
        }
        return labels;
    }

    // A direct CheckRun workflow name is only display metadata. Do not
    // infer it from URLs, fallbacks, commit statuses or other fields.
    private static string? ReadCheckDisplayWorkflow(JsonElement check, string? explicitName)
    {
        if (!IsLiteralCheckDisplayPart(explicitName)) return null;
        try
        {
            if (Value(check, "__typename") != "CheckRun" ||
                Property(check, "context").ValueKind != JsonValueKind.Undefined ||
                Property(check, "state").ValueKind != JsonValueKind.Undefined)
                return null;

            // A repeated JSON field is ambiguous even though the original
            // parser retains its existing raw-name fallback semantics.
            var seen = 0;
            var fields = 0;
            foreach (var property in check.EnumerateObject())
            {
                if (++fields > 64) return null;
                var field = property.NameEquals("name") ? 1 : property.NameEquals("workflowName") ? 2 :
                    property.NameEquals("__typename") ? 4 : 0;
                if ((seen & field) != 0) return null;
                seen |= field;
            }

            var workflow = Value(check, "workflowName");
            return IsLiteralCheckDisplayPart(workflow) ? workflow : null;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            // Optional escaped metadata may be malformed. The original
            // parsed name/status/conclusion remains usable and unqualified.
            return null;
        }
    }

    private static bool IsLiteralCheckDisplayPart(string? value) =>
        value is { Length: > 0 and <= 128 } && value == value.Trim() &&
        !value.Any(character => character is '/' or '\uFFFD' || char.IsWhiteSpace(character) && character != ' ') &&
        IsLiteralActivityText(value, multiline: false);

    private static void QualifyDuplicateCheckDisplayNames(List<PullRequestCheckItem> checks,
        IReadOnlyList<string?> workflows)
    {
        // Only bounded literal parts can yield a new label or collide with
        // one, so avoid hashing unbounded raw names for this optional view.
        var rawNames = checks.Where(check => check.Name.Length <= 259)
            .Select(check => check.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var group in Enumerable.Range(0, checks.Count).Where(index => checks[index].Name.Length <= 128)
                     .GroupBy(index => checks[index].Name, StringComparer.Ordinal))
        {
            if (group.Count() < 2) continue;
            var distinct = new HashSet<string>(StringComparer.Ordinal);
            var qualified = new List<(int Index, string Label)>();
            foreach (var index in group)
            {
                if (workflows[index] is not { } workflow || !distinct.Add(workflow)) break;
                var label = workflow + " / " + checks[index].Name;
                if (rawNames.Contains(label)) break;
                qualified.Add((index, label));
            }
            // Without all distinct literal workflow observations, keep the
            // whole name group intact. Never merge, sort or remove runs.
            // Neither part can contain '/', so qualified labels from other
            // name groups cannot collide with these labels.
            if (qualified.Count != group.Count()) continue;
            foreach (var (index, label) in qualified)
                checks[index] = checks[index] with { QualifiedDisplayName = label };
        }
    }

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static string? Value(JsonElement element, string key) =>
        Property(element, key) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;

    private async Task<(string StdOut, string? Error)> RunGhAsync(string cwd, IReadOnlyList<string> args, CancellationToken ct,
        bool boundedLocalTimeline = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var environment = new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1" };
            // Only the explicit verified-local timeline list adds commit
            // metadata. Keep the existing invocation/timeout, but bound both
            // pipes before parsing and never retry a failed enlarged read.
            var result = boundedLocalTimeline
                ? await _machine.RunBoundedLocalUtf8Async(cwd, "gh", args, 8 * 1024 * 1024, 64 * 1024,
                    timeout.Token, environment)
                : await _machine.RunAsync(cwd, "gh", args, timeout.Token, environment: environment);
            return result.ExitCode == 0 ? (result.StdOut, null)
                : ("", GitHubCliFailure(result.ExitCode, result.StdErr));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ("", GitHubTimeout);
        }
        catch (Exception error) when (boundedLocalTimeline && error is
            (InvalidDataException or System.Text.DecoderFallbackException or System.Text.EncoderFallbackException))
        {
            return ("", "GitHub 动态观察超出安全读取范围或编码无效。");
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            return ("", "无法启动 GitHub CLI (gh)。请确认已安装 gh，且项目目录存在。");
        }
    }
    private static readonly Regex RateLimitFailure = new(
        @"\b(?:rate limit|rate[-_]limited|too many requests)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string GitHubCliFailure(int exitCode, string standardError)
    {
        // Use gh's auth exit status and narrowly defined legacy/HTTP signals.
        // A generic 403 can be rate limiting, authorization, or policy, not sign-out.
        if (exitCode == 2) return "GitHub CLI 请求已取消。";
        if (exitCode == 4 || standardError.Split('\n').Any(IsAuthenticationFailure))
            return "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。";
        // Inspect only the reason. Never return the wrapped URL, request
        // detail, exception type or arbitrary stderr to the inspector.
        if (RateLimitFailure.IsMatch(standardError))
            return "已达到 GitHub 请求上限。请在限额重置后重试。";
        if (standardError.Split('\n').Any(IsGitHubTransportFailure))
            return GitHubNetworkUnavailable;
        // CLI output can contain account names, remote URLs, or credentials.
        // Present a fixed status rather than forwarding raw stderr to the inspector.
        return "无法读取 GitHub 仓库数据。请检查仓库访问权限和网络连接。";
    }

    private static bool IsGitHubTransportFailure(string line) =>
        line.Contains("no such host", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("network is unreachable", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("i/o timeout", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("TLS handshake timeout", StringComparison.OrdinalIgnoreCase);

    private static bool IsAuthenticationFailure(string line)
    {
        var error = line.AsSpan().Trim();
        return error.StartsWith("To get started with GitHub CLI, please run:", StringComparison.OrdinalIgnoreCase) ||
            error.StartsWith("You are not logged into any GitHub hosts", StringComparison.OrdinalIgnoreCase) ||
            error.StartsWith("HTTP 401:", StringComparison.OrdinalIgnoreCase) ||
            error.StartsWith("HTTP 401 ", StringComparison.OrdinalIgnoreCase) ||
            error.Equals("HTTP 401", StringComparison.OrdinalIgnoreCase) ||
            error.StartsWith("GraphQL: Bad credentials", StringComparison.OrdinalIgnoreCase);
    }

}
