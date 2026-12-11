using System.Diagnostics;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitQuickPublicationStatus
{
    Ready, NoStagedChanges, TargetUnavailable, Stale, WorkspaceChanged, IndexBusy, CommitFailed,
    CommittedWithoutPush, CommittedPushUnconfirmed, PushUnconfirmed, Pushed, ReceiptUnavailable, RemoteUnverified, AlreadyPushed,
    ConfirmedDestinationMissing, ConfirmedDestinationChanged, PushRejectedByRemote, PushRejectedNonFastForward,
    CommittedPushRejectedByRemote, CommittedPushRejectedNonFastForward
}

public sealed record GitQuickPublicationResult(GitQuickPublicationStatus Status, GitQuickPublicationPlan? Plan = null);

public sealed class GitQuickPublicationPlan
{
    private int _used;

    internal GitQuickPublicationPlan(GitRollbackExpectation checkout, GitPreparedCommit? staged, GitQuickPublicationTarget target)
    {
        Identity = checkout;
        Staged = staged;
        Target = target;
    }

    internal GitRollbackExpectation Identity { get; }
    public GitPreparedCommit? Staged { get; }
    public string Checkout => Identity.CheckoutRoot;
    public string Branch => Identity.BranchReference;
    public string CurrentCommit => Identity.Tip;
    internal GitQuickPublicationTarget Target { get; }
    public string Remote => Target.Remote;
    public string Endpoint => Target.Endpoint;
    public string RemoteBranch => Target.Destination;
    internal bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
}

internal sealed record GitQuickPublicationTarget(string Remote, string Endpoint, string Destination,
    string PullRemote, string PullReference, string? ExplicitPushRemote)
{
    public bool IsTriangular => Remote != PullRemote;
}

/// <summary>Produces a read-only confirmation plan for the checked-out branch's exact publication target.</summary>
public sealed partial class GitQuickPublication
{
    private readonly GitPublicationJournal? journal;
    private readonly GitHubPublication _github;

    public GitQuickPublication(GitPublicationJournal? journal = null) : this(journal, new()) { }

    internal GitQuickPublication(GitPublicationJournal? journal, GitHubPublication github)
    {
        this.journal = journal;
        _github = github;
    }

    private const string CommitMessage = "chore: workspace update";
    private readonly GitCommitPreparation _preparation = new();
    private readonly GitRollbackPreflight _identity = new();

    public async Task<GitQuickPublicationResult> PrepareAsync(string checkout, bool includeCommit, CancellationToken token = default)
    {
        try
        {
            if (!Path.IsPathFullyQualified(checkout) || !Directory.Exists(checkout))
                return new(GitQuickPublicationStatus.TargetUnavailable);
            GitPreparedCommit? staged = null;
            if (includeCommit)
            {
                var prepared = await _preparation.PrepareAsync(checkout, CommitMessage, token);
                if (prepared.Plan is not { } snapshot)
                    return new(prepared.Status switch
                    {
                        GitCommitPreparationStatus.NoStagedChanges => GitQuickPublicationStatus.NoStagedChanges,
                        GitCommitPreparationStatus.IndexBusy => GitQuickPublicationStatus.IndexBusy,
                        GitCommitPreparationStatus.Stale => GitQuickPublicationStatus.Stale,
                        _ => GitQuickPublicationStatus.TargetUnavailable
                    });
                staged = snapshot;
            }
            var identity = staged?.Identity ?? await ReadIdentityAsync(checkout, token);
            if (identity is null || await ReadTargetAsync(identity, token) is not { } target ||
                includeCommit && target.IsTriangular)
                return new(GitQuickPublicationStatus.TargetUnavailable);
            return new(GitQuickPublicationStatus.Ready, new(identity, staged, target));
        }
        catch (Exception error) when (Expected(error)) { return new(GitQuickPublicationStatus.TargetUnavailable); }
    }

    public async Task<GitQuickPublicationStatus> ExecuteConfirmedAsync(GitQuickPublicationPlan plan, Func<bool> isCurrent,
        CancellationToken token = default)
    {
        if (!plan.Consume()) return GitQuickPublicationStatus.Stale;
        var commitInvoked = false;
        var pushInvoked = false;
        GitPublicationJournal.JournalLock? tracking = null;
        try
        {
            if (!isCurrent()) return GitQuickPublicationStatus.WorkspaceChanged;
            if (await ReadIdentityAsync(plan.Checkout, token) != plan.Identity || !await MatchesTargetAsync(plan, token))
                return GitQuickPublicationStatus.Stale;

            GitQuickPublicationReceipt? prior = null;
            if (journal is not null)
            {
                tracking = journal.TryLock(plan.Identity);
                if (tracking is null) return GitQuickPublicationStatus.ReceiptUnavailable;
                prior = tracking.Read();
            }

            var commit = plan.CurrentCommit;
            if (plan.Staged is { } staged)
            {
                if (await _preparation.RevalidateAsync(staged, token) != GitCommitPreparationStatus.Ready)
                    return GitQuickPublicationStatus.Stale;
                if (!isCurrent()) return GitQuickPublicationStatus.WorkspaceChanged;

                // Pin the approved bytes through a private index, while holding
                // Git's ordinary live index lock to prevent normal index writers
                // from changing staging or checking out another branch mid-commit.
                var index = Path.Combine(staged.Identity.DirectoryIdentity!.Value.WorktreeDirectoryPath, "index");
                var lockPath = index + ".lock";
                FileStream indexLock;
                try { indexLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (File.Exists(lockPath)) { return GitQuickPublicationStatus.IndexBusy; }
                try
                {
                    var temporary = Directory.CreateTempSubdirectory("libercode-publication-");
                    try
                    {
                        var privateIndex = Path.Combine(temporary.FullName, "index");
                        if ((File.GetAttributes(index) & FileAttributes.ReparsePoint) != 0)
                            return GitQuickPublicationStatus.Stale;
                        File.Copy(index, privateIndex);
                        using (var stream = File.OpenRead(privateIndex))
                            if (Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, token)) != staged.IndexHash)
                                return GitQuickPublicationStatus.Stale;
                        if (await ReadIdentityAsync(plan.Checkout, token) != plan.Identity || !await MatchesTargetAsync(plan, token))
                            return GitQuickPublicationStatus.Stale;
                        if (!isCurrent()) return GitQuickPublicationStatus.WorkspaceChanged;

                        var tree = await GetLineAsync(plan.Checkout, ["write-tree"], token, privateIndex);
                        if (!IsCommit(tree)) return GitQuickPublicationStatus.CommitFailed;
                        if (!isCurrent()) return GitQuickPublicationStatus.WorkspaceChanged;

                        // Use normal git commit: do not bypass hooks or ignore
                        // the user's author, signing, or repository settings.
                        commitInvoked = true;
                        var result = await GitAsync(plan.Checkout, ["commit", "-m", staged.Message], token, privateIndex);
                        if (result.ExitCode != 0) return GitQuickPublicationStatus.CommitFailed;

                        var actual = await ReadIdentityAsync(plan.Checkout, token);
                        if (actual is null || actual.DirectoryIdentity != plan.Identity.DirectoryIdentity ||
                            actual.BranchReference != plan.Branch || actual.Tip == plan.CurrentCommit ||
                            await GetLineAsync(plan.Checkout, ["rev-list", "--parents", "-n", "1", actual.Tip, "--"], token) !=
                            $"{actual.Tip} {plan.CurrentCommit}" ||
                            await GetLineAsync(plan.Checkout, ["rev-parse", $"{actual.Tip}^{{tree}}"], token) != tree ||
                            await GetLineAsync(plan.Checkout, ["show", "--no-patch", "--format=%B", actual.Tip, "--"], token, allowTrailingBlank: true) != staged.Message)
                            return GitQuickPublicationStatus.CommittedWithoutPush;
                        commit = actual.Tip;
                    }
                    finally { DeleteBestEffort(() => temporary.Delete(recursive: true)); }
                }
                finally
                {
                    indexLock.Dispose();
                    DeleteBestEffort(() => File.Delete(lockPath));
                }
            }

            var current = await ReadIdentityAsync(plan.Checkout, token);
            if (current is null || current.DirectoryIdentity != plan.Identity.DirectoryIdentity ||
                current.BranchReference != plan.Branch || current.Tip != commit || !await MatchesTargetAsync(plan, token) ||
                !isCurrent())
                return commitInvoked ? GitQuickPublicationStatus.CommittedWithoutPush : GitQuickPublicationStatus.Stale;

            GitQuickPublicationReceipt? receipt = null;
            if (journal is not null)
            {
                receipt = new(plan.Checkout, plan.Branch, commit, plan.Remote, plan.Endpoint, plan.RemoteBranch, false,
                    prior?.Endpoint == plan.Endpoint && prior.Destination == plan.RemoteBranch ? prior.PullRequest : null)
                {
                    PullRemote = plan.Target.PullRemote,
                    PullReference = plan.Target.PullReference,
                    ExplicitPushRemote = plan.Target.ExplicitPushRemote
                };
                if (prior is not null && prior.Commit == commit && prior.Endpoint == plan.Endpoint && prior.Destination == plan.RemoteBranch)
                {
                    // A second click on either old entry is not authority to
                    // blindly retransmit a potentially completed first push.
                    return prior.Pushed
                        ? await CheckConfirmedDestinationAsync(prior, isCurrent, token)
                        : GitQuickPublicationStatus.PushUnconfirmed;
                }
                tracking!.Write(receipt);
            }
            pushInvoked = true;
            var push = await PushAsync(plan.Checkout, commit, plan.Endpoint, plan.RemoteBranch, token);
            if (push != GitQuickPublicationStatus.Pushed)
                return (commitInvoked, push) switch
                {
                    (true, GitQuickPublicationStatus.PushRejectedByRemote) => GitQuickPublicationStatus.CommittedPushRejectedByRemote,
                    (true, GitQuickPublicationStatus.PushRejectedNonFastForward) => GitQuickPublicationStatus.CommittedPushRejectedNonFastForward,
                    (true, _) => GitQuickPublicationStatus.CommittedPushUnconfirmed,
                    _ => push
                };
            if (receipt is not null) tracking!.Write(receipt with { Pushed = true });
            return GitQuickPublicationStatus.Pushed;
        }
        catch (Exception error) when (Expected(error) || error is OperationCanceledException or System.Text.Json.JsonException)
        {
            return pushInvoked
                ? commitInvoked ? GitQuickPublicationStatus.CommittedPushUnconfirmed : GitQuickPublicationStatus.PushUnconfirmed
                : commitInvoked ? GitQuickPublicationStatus.CommittedWithoutPush : GitQuickPublicationStatus.Stale;
        }
        finally { tracking?.Dispose(); }
    }

    private static async Task<GitQuickPublicationStatus> PushAsync(
        string checkout, string commit, string endpoint, string destination, CancellationToken ct)
    {
        var refspec = $"{commit}:{destination}";
        var result = await GitAsync(checkout, ["push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no", "--",
            endpoint, refspec], ct, publication: true);
        if (result.ExitCode == 0) return GitQuickPublicationStatus.Pushed;

        // Accept only Git's structured failure for the exact refspec. Keep
        // uncertain transports and local hooks unconfirmed; never display
        // server text, prompts or other stderr as part of the feedback.
        GitQuickPublicationStatus? rejection = null;
        foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\t');
            if (fields.Length != 3 || fields[0] != "!" || fields[1] != refspec) continue;
            if (rejection is not null) return GitQuickPublicationStatus.PushUnconfirmed;
            rejection = fields[2] switch
            {
                "[rejected] (non-fast-forward)" or "[rejected] (fetch first)" =>
                    GitQuickPublicationStatus.PushRejectedNonFastForward,
                var reason when reason == "[remote rejected]" || reason.StartsWith("[remote rejected] (", StringComparison.Ordinal) =>
                    GitQuickPublicationStatus.PushRejectedByRemote,
                _ => GitQuickPublicationStatus.PushUnconfirmed
            };
        }
        return rejection ?? GitQuickPublicationStatus.PushUnconfirmed;
    }

    private async Task<bool> MatchesTargetAsync(GitQuickPublicationPlan plan, CancellationToken token) =>
        await ReadTargetAsync(plan.Identity, token) == plan.Target;

    private async Task<GitRollbackExpectation?> ReadIdentityAsync(string checkout, CancellationToken token)
    {
        var tip = await GetLineAsync(checkout, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        if (!IsCommit(tip)) return null;
        var identity = await _identity.CaptureExpectationAsync(checkout, tip!, token);
        return identity?.Tip == tip ? identity : null;
    }

    private async Task<GitQuickPublicationTarget?> ReadTargetAsync(GitRollbackExpectation checkout,
        CancellationToken token)
    {
        var target = await GetLineAsync(checkout.CheckoutRoot, ["for-each-ref",
            "--format=%(refname)%09%(upstream:remotename)%09%(upstream:remoteref)", checkout.BranchReference], token,
            allowTab: true);
        var fields = target?.Split('\t');
        if (fields is not { Length: 3 } || fields[0] != checkout.BranchReference ||
            fields[1] is "" or "." || fields[1].StartsWith('-') ||
            !fields[2].StartsWith("refs/heads/", StringComparison.Ordinal) ||
            (await GitAsync(checkout.CheckoutRoot, ["check-ref-format", fields[2]], token)).ExitCode != 0)
            return null;
        var branch = checkout.BranchReference["refs/heads/".Length..];
        var (explicitOk, explicitRemote) = await ReadUniqueConfigAsync($"branch.{branch}.pushRemote");
        if (!explicitOk) return null;
        var publicationRemote = explicitRemote ?? fields[1];
        if (!IsRemoteName(publicationRemote)) return null;
        var triangular = publicationRemote != fields[1];
        if (!triangular)
        {
            // Do not use the global default to add a different publication
            // destination implicitly. A triangular push requires branch intent.
            var (defaultOk, defaultRemote) = await ReadUniqueConfigAsync("remote.pushDefault");
            if (!defaultOk || defaultRemote is not null && defaultRemote != publicationRemote) return null;
        }
        var destination = triangular ? checkout.BranchReference : fields[2];
        if ((await GitAsync(checkout.CheckoutRoot, ["check-ref-format", destination], token)).ExitCode != 0)
            return null;
        var endpoint = await GetLineAsync(checkout.CheckoutRoot, ["remote", "get-url", "--push", "--all", "--", publicationRemote], token);
        if (endpoint is null || !IsSupportedEndpoint(endpoint)) return null;

        // Passing a literal endpoint avoids an altered remote name or
        // remote.*.push, but Git can still rewrite a literal URL before open.
        var rewrites = await GitAsync(checkout.CheckoutRoot, ["config", "-z", "--get-regexp", @"^url\..*\.pushinsteadof$"], token);
        if (rewrites.ExitCode is not (0 or 1) || rewrites.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(entry =>
            entry.IndexOf('\n') is var separator && (separator < 0 || endpoint.StartsWith(entry[(separator + 1)..], StringComparison.Ordinal))) ||
            await GetLineAsync(checkout.CheckoutRoot, ["ls-remote", "--get-url", "--", endpoint], token) != endpoint)
            return null;
        return new(publicationRemote, endpoint, destination, fields[1], fields[2], explicitRemote);

        async Task<(bool Ok, string? Value)> ReadUniqueConfigAsync(string key)
        {
            var config = await GitAsync(checkout.CheckoutRoot, ["config", "--null", "--get-all", key], token);
            if (config.ExitCode == 1 && config.StdOut.Length == 0) return (true, null);
            if (config.ExitCode != 0 || config.StdOut.Length < 2 || config.StdOut.IndexOf('\0') != config.StdOut.Length - 1)
                return (false, null);
            var value = config.StdOut[..^1];
            return IsRemoteName(value) ? (true, value) : (false, null);
        }

        static bool IsRemoteName(string value) => value.Length is > 0 and <= 4096 && value != "." &&
            !value.StartsWith('-') && !value.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) ||
                char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format);
    }

    private static bool IsSupportedEndpoint(string endpoint)
    {
        if (OperatingSystem.IsWindows() && endpoint.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (Path.IsPathFullyQualified(endpoint) && Directory.Exists(endpoint)) return true;
        if (endpoint.IndexOfAny(['?', '#']) >= 0 || endpoint.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch))) return false;
        if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && endpoint.Contains("://", StringComparison.Ordinal))
        {
            // Never surface a secret from embedded HTTP credentials.
            return uri.Host.Length > 0 && (uri.Scheme == "https" && uri.UserInfo.Length == 0 ||
                uri.Scheme == "ssh" && !uri.UserInfo.Contains(':', StringComparison.Ordinal));
        }
        var colon = endpoint.IndexOf(':');
        // Git's usual [user@]host:path SSH syntax. Reject arbitrary remote helpers (e.g. foo::...).
        return colon > 0 && colon + 1 < endpoint.Length && endpoint[colon + 1] != ':' &&
            endpoint.AsSpan(0, colon).IndexOfAny('/', '\\') < 0 &&
            endpoint[..colon].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '@' or '.' or '-' or '_');
    }

    private static async Task<string?> GetLineAsync(string checkout, string[] args, CancellationToken token,
        string? index = null, bool allowTab = false, bool allowTrailingBlank = false)
    {
        var result = await GitAsync(checkout, args, token, index);
        var value = result.StdOut;
        if (allowTrailingBlank) value = value.TrimEnd('\r', '\n');
        else if (value.EndsWith("\r\n", StringComparison.Ordinal)) value = value[..^2];
        else if (value.EndsWith('\n')) value = value[..^1];
        return result.ExitCode == 0 && value.Length is > 0 and <= 4096 &&
            !value.Any(ch => (char.IsControl(ch) && !(allowTab && ch == '\t')) ||
                char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
            ? value : null;
    }

    private static bool IsCommit(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);

    private static Task<(int ExitCode, string StdOut, string StdErr)> GitAsync(string checkout,
        string[] args, CancellationToken token, string? index = null, bool publication = false)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = checkout };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = publication ? "file:https:ssh" : "";
        if (!publication) start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        if (index is not null) start.Environment["GIT_INDEX_FILE"] = index;
        foreach (var argument in new[] { "-c", "core.fsmonitor=false", "-c", "maintenance.auto=false",
            "-c", "push.autoSetupRemote=false", "-c", "http.followRedirects=false" }.Concat(args))
            start.ArgumentList.Add(argument);
        return ProjectMachine.RunProcessAsync(start, null, token);
    }

    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;

    private static void DeleteBestEffort(Action delete)
    {
        try { delete(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
