using System.Diagnostics;
using System.Text.Json;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitPullRequestPublicationStatus { Unavailable, Stale, Ready, Existing, Created, AwaitingConfirmation }
public sealed record GitPullRequestReview(GitQuickPublicationReceipt Receipt, string Repository, long RepositoryId,
    string Base, string Head, string Title);
public sealed record GitPullRequestPublicationResult(GitPullRequestPublicationStatus Status,
    GitPullRequestReview? Review = null, string? Url = null);

public sealed partial class GitQuickPublication
{
    public async Task<GitPullRequestPublicationResult> PreparePullRequestAsync(string checkout,
        CancellationToken token = default)
    {
        try
        {
            if (await GetCurrentReceiptAsync(checkout, token) is not { Pushed: true } receipt ||
                GitHubPublication.RepositoryFromEndpoint(receipt.Endpoint) is not { } repository ||
                await _github.ReadRepositoryAsync(checkout, repository, token) is not { } repo)
                return new(GitPullRequestPublicationStatus.Unavailable);
            var head = receipt.Destination["refs/heads/".Length..];
            if (repo.Base == head || (await GitAsync(checkout, ["check-ref-format", "refs/heads/" + repo.Base], token)).ExitCode != 0 ||
                !await _github.HasHeadAsync(checkout, repository, head, receipt.Commit, token))
                return new(GitPullRequestPublicationStatus.Stale);
            if (await GetLineAsync(checkout, ["show", "--no-patch", "--format=%s", receipt.Commit, "--"], token) is not
                { Length: > 0 and <= 256 } title) return new(GitPullRequestPublicationStatus.Unavailable);
            var review = new GitPullRequestReview(receipt, repository, repo.Id, repo.Base, head, title);
            using var hosted = journal?.TryLockPullRequest(repo.Id, head, create: false);
            if (hosted is null) return new(GitPullRequestPublicationStatus.AwaitingConfirmation);
            var previousAttempt = hosted.Read()?.PullRequest;
            if (previousAttempt is not null && (previousAttempt.Base != repo.Base || previousAttempt.Repository != repository))
                return new(GitPullRequestPublicationStatus.AwaitingConfirmation);
            return await _github.ReadExistingAsync(checkout, review, token) is { Available: true } result
                ? result.Url is not null ? new(GitPullRequestPublicationStatus.Existing, Url: result.Url)
                    : previousAttempt is not null || receipt.PullRequest is not null ? new(GitPullRequestPublicationStatus.AwaitingConfirmation)
                        : new(GitPullRequestPublicationStatus.Ready, review)
                : new(GitPullRequestPublicationStatus.Unavailable);
        }
        catch (Exception error) when (Expected(error) || error is JsonException or OperationCanceledException)
        {
            return new(GitPullRequestPublicationStatus.Unavailable);
        }
    }

    public async Task<GitPullRequestPublicationResult> CreatePullRequestConfirmedAsync(GitPullRequestReview review,
        Func<bool> isCurrent, CancellationToken token = default)
    {
        var attempted = false;
        try
        {
            var receipt = review.Receipt;
            if (journal is null || !isCurrent() || !receipt.Pushed ||
                GitHubPublication.RepositoryFromEndpoint(receipt.Endpoint) != review.Repository ||
                receipt.Destination != "refs/heads/" + review.Head || review.Base == review.Head ||
                await ReadIdentityAsync(receipt.Checkout, token) is not { } identity ||
                !await MatchesReceiptAsync(identity, receipt, token))
                return new(GitPullRequestPublicationStatus.Stale);
            using var locked = journal.TryLock(identity, create: false);
            if (locked?.Read() != receipt) return new(GitPullRequestPublicationStatus.Stale);
            using var hosted = journal.TryLockPullRequest(review.RepositoryId, review.Head);
            if (hosted is null) return new(GitPullRequestPublicationStatus.AwaitingConfirmation);
            var attempt = new GitPublicationPullRequestAttempt(review.RepositoryId, review.Repository, review.Base, review.Head);
            var prior = hosted.Read()?.PullRequest ?? receipt.PullRequest;
            if (prior is not null && prior with { ConfirmedUrl = null } != attempt)
                return new(GitPullRequestPublicationStatus.AwaitingConfirmation);

            var repository = await _github.ReadRepositoryAsync(receipt.Checkout, review.Repository, token);
            if (repository is not { } repo || repo.Id != review.RepositoryId || repo.Base != review.Base ||
                !await _github.HasHeadAsync(receipt.Checkout, review.Repository, review.Head, receipt.Commit, token) ||
                await GetLineAsync(receipt.Checkout, ["show", "--no-patch", "--format=%s", receipt.Commit, "--"], token) != review.Title)
                return new(GitPullRequestPublicationStatus.Stale);
            var existing = await _github.ReadExistingAsync(receipt.Checkout, review, token);
            if (!existing.Available) return new(GitPullRequestPublicationStatus.Unavailable);
            if (!isCurrent()) return new(GitPullRequestPublicationStatus.Stale);
            if (existing.Url is { } existingUrl)
            {
                var verified = receipt with { PullRequest = attempt with { ConfirmedUrl = existingUrl } };
                hosted.Write(verified);
                locked.Write(verified);
                return new(GitPullRequestPublicationStatus.Existing, Url: existingUrl);
            }
            if (prior is not null) return new(GitPullRequestPublicationStatus.AwaitingConfirmation);
            if (!await _github.HasHeadAsync(receipt.Checkout, review.Repository, review.Head, receipt.Commit, token) ||
                await _github.ReadRepositoryAsync(receipt.Checkout, review.Repository, token) is not { } confirmedRepo ||
                confirmedRepo.Id != review.RepositoryId || confirmedRepo.Base != review.Base ||
                await ReadIdentityAsync(receipt.Checkout, token) != identity ||
                !await MatchesReceiptAsync(identity, receipt, token) || !isCurrent())
                return new(GitPullRequestPublicationStatus.Stale);

            // No retry of a write that might have reached GitHub. A repeated
            // action can reconcile the existing PR, never blindly send again.
            var started = receipt with { PullRequest = attempt };
            hosted.Write(started);
            locked.Write(started);
            attempted = true;
            var url = await _github.CreateAsync(receipt.Checkout, review, token);
            if (url is null) return new(GitPullRequestPublicationStatus.AwaitingConfirmation);
            var published = receipt with { PullRequest = attempt with { ConfirmedUrl = url } };
            hosted.Write(published);
            locked.Write(published);
            return new(GitPullRequestPublicationStatus.Created, Url: url);
        }
        catch (Exception error) when (Expected(error) || error is JsonException or OperationCanceledException)
        {
            return new(attempted ? GitPullRequestPublicationStatus.AwaitingConfirmation : GitPullRequestPublicationStatus.Unavailable);
        }
    }
}

/// <summary>Limited to explicit same-repository github.com PRs using preexisting gh authentication.</summary>
internal sealed class GitHubPublication(
    Func<ProcessStartInfo, CancellationToken, Task<(int ExitCode, string StdOut, string StdErr)>>? fakeTransport = null)
{
    internal static string? RepositoryFromEndpoint(string endpoint)
    {
        if (endpoint.Contains('%') || endpoint.Contains('\\') || endpoint.Any(char.IsWhiteSpace) ||
            endpoint.Split('/').Any(part => part is "." or "..")) return null;
        if (endpoint.StartsWith("git@github.com:", StringComparison.Ordinal))
            endpoint = "ssh://git@github.com/" + endpoint["git@github.com:".Length..];
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Host != "github.com" ||
            !uri.IsDefaultPort || uri.Fragment.Length != 0 || uri.Query.Length != 0 ||
            !(uri.Scheme == "https" && uri.UserInfo.Length == 0 || uri.Scheme == "ssh" && uri.UserInfo == "git")) return null;
        var name = uri.AbsolutePath.Trim('/');
        if (name.EndsWith(".git", StringComparison.Ordinal)) name = name[..^4];
        var parts = name.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length is > 0 and <= 100 && part is not ("." or "..") &&
            part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')) ? name : null;
    }

    internal async Task<(long Id, string Base)?> ReadRepositoryAsync(string checkout, string repository,
        CancellationToken token)
    {
        using var json = await ApiAsync(checkout, "GET", $"repos/{repository}", [], token);
        if (json is null) return null;
        var repo = json.RootElement;
        return string.Equals(Text(repo, "full_name"), repository, StringComparison.OrdinalIgnoreCase) &&
            Id(repo) is { } id && Text(repo, "default_branch") is { Length: > 0 and <= 240 } branch &&
            Field(repo, "archived").ValueKind == JsonValueKind.False &&
            Field(repo, "disabled").ValueKind == JsonValueKind.False &&
            Field(Field(repo, "permissions"), "push").ValueKind == JsonValueKind.True ? (id, branch) : null;
    }

    internal async Task<bool> HasHeadAsync(string checkout, string repository, string branch, string expected,
        CancellationToken token)
    {
        var route = string.Join('/', branch.Split('/').Select(Uri.EscapeDataString));
        using var json = await ApiAsync(checkout, "GET", $"repos/{repository}/git/ref/heads/{route}", [], token);
        return json is not null && Text(json.RootElement, "ref") == "refs/heads/" + branch &&
            string.Equals(Text(Field(json.RootElement, "object"), "sha"), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal async Task<(bool Available, string? Url)> ReadExistingAsync(string checkout, GitPullRequestReview review,
        CancellationToken token)
    {
        var owner = review.Repository[..review.Repository.IndexOf('/')];
        var query = "state=open&per_page=100&head=" + Uri.EscapeDataString(owner + ":" + review.Head) + "&base=" + Uri.EscapeDataString(review.Base);
        using var json = await ApiAsync(checkout, "GET", $"repos/{review.Repository}/pulls?{query}", [], token);
        if (json?.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() > 1) return (false, null);
        if (json.RootElement.GetArrayLength() == 0) return (true, null);
        var url = VerifiedUrl(json.RootElement[0], review);
        return (url is not null, url);
    }

    internal async Task<string?> CreateAsync(string checkout, GitPullRequestReview review, CancellationToken token)
    {
        using var json = await ApiAsync(checkout, "POST", $"repos/{review.Repository}/pulls",
            ["-f", "head=" + review.Head, "-f", "base=" + review.Base, "-f", "title=" + review.Title, "-f", "body="], token);
        return json is null ? null : VerifiedUrl(json.RootElement, review);
    }

    private static string? VerifiedUrl(JsonElement pull, GitPullRequestReview review)
    {
        var head = Field(pull, "head");
        var @base = Field(pull, "base");
        if (Text(pull, "state") != "open" || Text(head, "ref") != review.Head || Text(@base, "ref") != review.Base ||
            !string.Equals(Text(head, "sha"), review.Receipt.Commit, StringComparison.OrdinalIgnoreCase) ||
            !MatchesRepository(Field(head, "repo"), review) || !MatchesRepository(Field(@base, "repo"), review) ||
            Field(pull, "number") is not { ValueKind: JsonValueKind.Number } numeric || !numeric.TryGetInt32(out var number) || number <= 0 ||
            Text(pull, "html_url") is not { } url) return null;
        var expected = FormattableString.Invariant($"https://github.com/{review.Repository}/pull/{number}");
        return url.Equals(expected, StringComparison.OrdinalIgnoreCase) ? expected : null;
    }

    private static bool MatchesRepository(JsonElement repo, GitPullRequestReview review) =>
        Id(repo) == review.RepositoryId && string.Equals(Text(repo, "full_name"), review.Repository, StringComparison.OrdinalIgnoreCase);

    private static JsonElement Field(JsonElement json, string key) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement json, string key) => Field(json, key) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;
    private static long? Id(JsonElement json) => Field(json, "id") is { ValueKind: JsonValueKind.Number } item &&
        item.TryGetInt64(out var id) && id > 0 ? id : null;

    private async Task<JsonDocument?> ApiAsync(string checkout, string method, string path,
        string[] fields, CancellationToken token)
    {
        var process = new ProcessStartInfo("gh") { WorkingDirectory = checkout };
        process.Environment.Remove("GH_REPO");
        process.Environment.Remove("GH_HOST");
        process.Environment["GH_PROMPT_DISABLED"] = "1";
        process.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        foreach (var arg in new[] { "api", "--hostname", "github.com", "--method", method, path,
            "-H", "Accept: application/vnd.github+json" }.Concat(fields))
            process.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var result = fakeTransport is null ? await ProjectMachine.RunProcessAsync(process, null, timeout.Token)
            : await fakeTransport(process, timeout.Token);
        return result.ExitCode == 0 && result.StdOut.Length is > 0 and <= 1_048_576 ? JsonDocument.Parse(result.StdOut) : null;
    }
}
