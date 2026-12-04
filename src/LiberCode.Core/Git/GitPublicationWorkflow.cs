using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public sealed record GitPublicationIntent(
    string LocalBranch, string RemoteName, string RemoteBranch, string? PullRequestRepository = null,
    string? BaseBranch = null);

public enum GitPublicationStage { Push, PullRequest, Complete }

public enum GitPublicationStop
{
    None, TargetChanged, RemoteReadFailed, PushUnconfirmed, PublishedHeadChanged,
    PullRequestLookupFailed, PullRequestUnconfirmed, PullRequestReconciliationRequired
}

public sealed class GitPublicationTarget
{
    internal GitPublicationTarget(string checkout, string gitDirectory, string? machine, GitPublicationIntent intent,
        string commit, string pushRepository, string pushEndpoint)
    {
        Checkout = checkout;
        GitDirectory = gitDirectory;
        Machine = machine;
        Intent = intent;
        Commit = commit;
        PushRepository = pushRepository;
        PushEndpoint = pushEndpoint;
    }

    public string Checkout { get; }
    public string? Machine { get; }
    public GitPublicationIntent Intent { get; }
    public string Commit { get; }
    public string PushRepository { get; }

    /// <summary>The exact effective endpoint for the transport. Capture rejects credential-bearing URLs.</summary>
    public string PushEndpoint { get; }

    internal string GitDirectory { get; }

    // Receipts derived from one confirmation all share this in-process gate.
    // Keep only verified progress, never assume an ambiguous transport succeeded.
    internal SemaphoreSlim ContinuationGate { get; } = new(1, 1);
    internal GitPublicationReceipt? VerifiedProgress { get; set; }
    // Set before attempting to create a PR: even transport cancellation may
    // have arrived after the server accepted the write.
    internal bool PullRequestCreationNeedsReconciliation { get; set; }
}

public sealed class GitPublicationReceipt
{
    internal GitPublicationReceipt(GitPublicationTarget target, GitPublicationStage stage,
        GitPublicationStop stop = GitPublicationStop.None, Uri? pullRequest = null)
    {
        Target = target;
        Stage = stage;
        Stop = stop;
        PullRequest = pullRequest;
    }

    public GitPublicationTarget Target { get; }
    public GitPublicationStage Stage { get; }
    public GitPublicationStop Stop { get; }
    public Uri? PullRequest { get; }
    public bool PushVerified => Stage != GitPublicationStage.Push;
}

public sealed record GitPublishedHeadIdentity(string Endpoint, string FullRef);
public sealed record GitPublishedHead(bool Succeeded, string? Commit = null, GitPublishedHeadIdentity? Identity = null);
public sealed record GitPublishedPullRequestIdentity(string HeadRepository, string HeadRef, string BaseRepository, string BaseRef);
public sealed record GitPublishedPullRequest(bool Succeeded, Uri? Link = null, GitPublishedPullRequestIdentity? Identity = null)
{
    // Only an authoritative negative create acknowledgement can set this.
    // An empty lookup, a generic failure and timeouts are not proof.
    public bool CreateDefinitelyNotApplied { get; init; }
}

/// <summary>Provider transport. A push uses the exact commit, full destination ref and bound endpoint,
/// never a moving HEAD/remote alias. It must be non-forcing, with no branch or upstream changes,
/// and reject an unexpected remote head. Successful head reads report the endpoint and
/// full ref actually queried, including when the ref does not exist. PR methods address exact head repository/ref and base
/// repository/ref, never CLI defaults. If a link is returned, include the actual hosted repositories
/// and full refs read from the PR, not values echoed from the request. A successful no-match lookup
/// returns neither a link nor identity. An authoritative rejection that guarantees no mutation
/// may return CreateDefinitelyNotApplied, with the exact observed identity and no link.
/// Default failures, ambiguous replies and cancellation require read-only reconciliation.</summary>
public interface IGitPublicationBackend
{
    Task<GitPublishedHead> ReadHeadAsync(GitPublicationTarget target, CancellationToken token);
    Task PushAsync(GitPublicationTarget target, string? previouslyObservedHead, CancellationToken token);
    Task<GitPublishedPullRequest> FindOpenPullRequestAsync(GitPublicationTarget target, CancellationToken token);
    Task<GitPublishedPullRequest> OpenPullRequestAsync(GitPublicationTarget target, CancellationToken token);
}

/// <summary>Continues publication of an existing commit. This service never stages, commits,
/// checks out a branch, or selects a different remote on a retry.</summary>
public sealed class GitPublicationWorkflow(IGitPublicationBackend backend, ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;

    public async Task<GitPublicationReceipt?> CaptureAsync(string directory, GitPublicationIntent intent,
        CancellationToken token = default)
    {
        if (!_machine.IsAbsolute(directory) || !ValidRemoteName(intent.RemoteName) ||
            intent.LocalBranch.Length == 0 || intent.RemoteBranch.Length == 0 ||
            (intent.PullRequestRepository is null) != (intent.BaseBranch is null) ||
            intent.BaseBranch is { } @base && (@base.Length == 0 ||
                string.Equals(intent.LocalBranch, @base, StringComparison.Ordinal) ||
                string.Equals(intent.RemoteBranch, @base, StringComparison.Ordinal)))
            return null;

        foreach (var branch in new[] { intent.LocalBranch, intent.RemoteBranch, intent.BaseBranch }.OfType<string>())
            if ((await Git(directory, ["check-ref-format", $"refs/heads/{branch}"], token)).ExitCode != 0) return null;

        var snapshot = await ObserveAsync(() => ReadCheckoutAsync(directory, intent, token), (GitPublicationTarget?)null);
        if (snapshot is null) return null;
        return new(snapshot, GitPublicationStage.Push);
    }

    // A caller presents and confirms the captured plan before invoking this
    // method. A retry takes the old receipt, never a fresh default-branch plan.
    public async Task<GitPublicationReceipt> ContinueAsync(GitPublicationReceipt receipt, CancellationToken token = default)
    {
        if (receipt.Stage == GitPublicationStage.Complete) return receipt;
        var target = receipt.Target;
        await target.ContinuationGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (target.VerifiedProgress is { Stage: GitPublicationStage.Complete } completed)
                return await MatchesAsync(target, token) ? completed : new(target, receipt.Stage, GitPublicationStop.TargetChanged);
            if (receipt.Stage == GitPublicationStage.Push &&
                target.VerifiedProgress is { Stage: GitPublicationStage.PullRequest } pushVerified)
                receipt = pushVerified;
            return await ContinueConfirmedTargetAsync(receipt, token);
        }
        finally { target.ContinuationGate.Release(); }
    }

    private async Task<GitPublicationReceipt> ContinueConfirmedTargetAsync(GitPublicationReceipt receipt, CancellationToken token)
    {
        var target = receipt.Target;
        if (!await MatchesAsync(target, token)) return Fail(receipt.Stage, GitPublicationStop.TargetChanged);

        if (receipt.Stage == GitPublicationStage.Push)
        {
            var head = await ReadPublishedHeadAsync(target, token);
            if (!ValidHead(target, head)) return Fail(GitPublicationStage.Push, GitPublicationStop.RemoteReadFailed);
            if (!EqualCommit(head.Commit, target.Commit))
            {
                // Recheck before the side effect. The adapter pins the commit,
                // endpoint and remote ref, so a concurrent checkout cannot alter the payload.
                if (!await MatchesAsync(target, token)) return Fail(GitPublicationStage.Push, GitPublicationStop.TargetChanged);
                try { await backend.PushAsync(target, head.Commit, token); }
                catch (Exception e) when (TransportFailed(e))
                {
                    // Transport failure can be reported after the server accepted the push.
                    // Probe before interpreting failure, and probe again on a later retry.
                }
                if (!ValidHead(target, head = await ReadPublishedHeadAsync(target, token)) || !EqualCommit(head.Commit, target.Commit))
                    return Fail(GitPublicationStage.Push, GitPublicationStop.PushUnconfirmed);
            }
            if (target.Intent.PullRequestRepository is null) return Complete();
            // This milestone survives cancellation or an ambiguous PR reply
            // even when a caller retries from the original pre-push receipt.
            target.VerifiedProgress = new(target, GitPublicationStage.PullRequest);
        }

        if (!await MatchesAsync(target, token)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.TargetChanged);
        var published = await ReadPublishedHeadAsync(target, token);
        if (!ValidHead(target, published)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.RemoteReadFailed);
        if (!EqualCommit(published.Commit, target.Commit)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.PublishedHeadChanged);

        var existing = await ObserveAsync(() => backend.FindOpenPullRequestAsync(target, token), new GitPublishedPullRequest(false));
        if (!existing.Succeeded || existing.CreateDefinitelyNotApplied ||
            (existing.Link is null ? existing.Identity is not null : !MatchesPullRequest(target, existing)))
            return Fail(GitPublicationStage.PullRequest, GitPublicationStop.PullRequestLookupFailed);
        // A checkout can change while transport is resolving a matching PR.
        if (!await MatchesAsync(target, token)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.TargetChanged);
        if (existing.Link is null && target.PullRequestCreationNeedsReconciliation)
            return Fail(GitPublicationStage.PullRequest, GitPublicationStop.PullRequestReconciliationRequired);

        // Even an exact hosted match does not prove the PR currently points
        // to our verified published commit if the branch moved during lookup.
        published = await ReadPublishedHeadAsync(target, token);
        if (!ValidHead(target, published)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.RemoteReadFailed);
        if (!EqualCommit(published.Commit, target.Commit)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.PublishedHeadChanged);
        // The final remote probe was awaited; recheck local identity at the
        // write boundary without changing the already-verified push milestone.
        if (!await MatchesAsync(target, token)) return Fail(GitPublicationStage.PullRequest, GitPublicationStop.TargetChanged);
        if (existing.Link is { } known) return Complete(known);

        token.ThrowIfCancellationRequested();
        target.PullRequestCreationNeedsReconciliation = true;
        var result = await ObserveAsync(() => backend.OpenPullRequestAsync(target, token), new GitPublishedPullRequest(false));
        if (result.Succeeded && !result.CreateDefinitelyNotApplied && MatchesPullRequest(target, result))
            return Complete(result.Link);
        if (!result.Succeeded && result.Link is null && result.CreateDefinitelyNotApplied &&
            MatchesPullRequestIdentity(target, result.Identity))
            target.PullRequestCreationNeedsReconciliation = false; // An explicit continuation can retry the write.
        return Fail(GitPublicationStage.PullRequest, GitPublicationStop.PullRequestUnconfirmed);

        GitPublicationReceipt Complete(Uri? link = null) =>
            target.VerifiedProgress = new(target, GitPublicationStage.Complete, pullRequest: link);

        GitPublicationReceipt Fail(GitPublicationStage stage, GitPublicationStop reason) => new(target, stage, reason);
    }

    private Task<GitPublishedHead> ReadPublishedHeadAsync(GitPublicationTarget target, CancellationToken token) =>
        ObserveAsync(() => backend.ReadHeadAsync(target, token), new GitPublishedHead(false));

    private static async Task<T> ObserveAsync<T>(Func<Task<T>> observe, T failure)
    {
        try { return await observe(); }
        catch (Exception error) when (TransportFailed(error)) { return failure; }
    }

    private static bool TransportFailed(Exception error) =>
        error is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception;

    private async Task<bool> MatchesAsync(GitPublicationTarget target, CancellationToken token)
    {
        if (!string.Equals(target.Machine, _machine.Host, StringComparison.Ordinal)) return false;
        var current = await ObserveAsync(() => ReadCheckoutAsync(target.Checkout, target.Intent, token), (GitPublicationTarget?)null);
        return current is not null && _machine.PathComparer.Equals(current.Checkout, target.Checkout) &&
            _machine.PathComparer.Equals(current.GitDirectory, target.GitDirectory) &&
            EqualCommit(current.Commit, target.Commit) && current.PushEndpoint == target.PushEndpoint;
    }

    private async Task<GitPublicationTarget?> ReadCheckoutAsync(string directory, GitPublicationIntent intent,
        CancellationToken token)
    {
        var root = await ReadLineAsync(directory, ["rev-parse", "--show-toplevel"], token);
        if (root is null || !_machine.IsAbsolute(root)) return null;
        var gitDirectory = await ReadLineAsync(root, ["rev-parse", "--absolute-git-dir"], token);
        if (gitDirectory is null || !_machine.IsAbsolute(gitDirectory)) return null;
        if (await ReadLineAsync(root, ["symbolic-ref", "--quiet", "HEAD"], token) != $"refs/heads/{intent.LocalBranch}") return null;
        var commit = await ReadLineAsync(root, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        if (!IsCommit(commit)) return null;

        // --all is intentional: a remote configured to push to several URLs
        // cannot be represented by one confirmed destination.
        var endpoint = await ReadLineAsync(root, ["remote", "get-url", "--push", "--all", "--", intent.RemoteName], token);
        if (endpoint is null || RepositoryFromEndpoint(endpoint) is not { } repository ||
            intent.PullRequestRepository is { } requested && (!ValidRepository(requested) ||
                !string.Equals(requested.Split('/')[0], repository.Split('/')[0], StringComparison.OrdinalIgnoreCase)))
            return null;

        return new(root, gitDirectory, _machine.Host, intent, commit!, repository, endpoint);
    }

    private async Task<string?> ReadLineAsync(string directory, string[] arguments, CancellationToken token)
    {
        var value = await Git(directory, arguments, token);
        var line = value.StdOut.TrimEnd('\r', '\n');
        return value.ExitCode == 0 && line.Length > 0 && !line.Any(char.IsControl) ? line : null;
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> Git(string directory, string[] arguments, CancellationToken token) =>
        _machine.RunAsync(directory, "git", arguments, token);

    private static bool ValidRemoteName(string name) => name.Length > 0 && name[0] != '-' &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    private static bool IsCommit(string? candidate) => candidate is { Length: 40 or 64 } && candidate.All(char.IsAsciiHexDigit);
    private static bool EqualCommit(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    private static bool ValidHead(GitPublicationTarget target, GitPublishedHead head) =>
        head.Succeeded && (head.Commit is null || IsCommit(head.Commit)) && head.Identity is { } identity &&
        string.Equals(identity.Endpoint, target.PushEndpoint, StringComparison.Ordinal) &&
        string.Equals(identity.FullRef, $"refs/heads/{target.Intent.RemoteBranch}", StringComparison.Ordinal);

    private static string? RepositoryFromEndpoint(string endpoint)
    {
        if (endpoint.Contains('%') || endpoint.Contains('\\') || endpoint.Any(char.IsWhiteSpace) ||
            endpoint.Split('/').Any(part => part is "." or ".."))
            return null;
        if (!endpoint.Contains("://", StringComparison.Ordinal) && endpoint.IndexOf(':') is var colon && colon > 0)
            endpoint = $"ssh://{endpoint[..colon]}/{endpoint[(colon + 1)..]}";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "ssh") || !uri.IsDefaultPort ||
            uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            uri.Scheme == "https" && uri.UserInfo.Length > 0 ||
            uri.Scheme == "ssh" && uri.UserInfo is not ("" or "git"))
            return null;
        var path = uri.AbsolutePath.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        var repository = $"{uri.Host}/{path}";
        return ValidRepository(repository) ? repository : null;
    }

    private static bool ValidRepository(string repository)
    {
        var parts = repository.Split('/');
        return parts.Length == 3 && Uri.CheckHostName(parts[0]) is UriHostNameType.Dns &&
            parts.Skip(1).All(part => part.Length > 0 && part is not ("." or "..") &&
                part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'));
    }

    private static bool MatchesPullRequest(GitPublicationTarget target, GitPublishedPullRequest result) =>
        result.Link is { } link && MatchesPullRequestRepository(target, link) &&
        MatchesPullRequestIdentity(target, result.Identity);

    private static bool MatchesPullRequestIdentity(GitPublicationTarget target, GitPublishedPullRequestIdentity? identity) =>
        identity is not null && string.Equals(identity.HeadRepository, target.PushRepository, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(identity.HeadRef, $"refs/heads/{target.Intent.RemoteBranch}", StringComparison.Ordinal) &&
        string.Equals(identity.BaseRepository, target.Intent.PullRequestRepository, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(identity.BaseRef, $"refs/heads/{target.Intent.BaseBranch}", StringComparison.Ordinal);

    private static bool MatchesPullRequestRepository(GitPublicationTarget target, Uri link)
    {
        if (!link.IsAbsoluteUri || link.Scheme != "https" || !link.IsDefaultPort || link.UserInfo.Length > 0 ||
            link.Query.Length > 0 || link.Fragment.Length > 0 || target.Intent.PullRequestRepository is not { } repository)
            return false;
        var parts = link.AbsolutePath.Trim('/').Split('/');
        return parts.Length == 4 && parts[2] == "pull" && parts[3].All(char.IsAsciiDigit) &&
            int.TryParse(parts[3], out var number) && number > 0 &&
            string.Equals($"{link.Host}/{parts[0]}/{parts[1]}", repository, StringComparison.OrdinalIgnoreCase);
    }
}
