using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitLocalPushStatus
{
    Verified, ConfirmationUsed, CheckoutChanged, RemoteChanged, ReadFailed, PushRejected, PushUnconfirmed
}

public sealed class GitLocalPushPlan
{
    internal GitLocalPushPlan(string checkout, string gitDirectory, string localRef, string commit,
        string bareRepository, string remoteRef, string? observedRemoteCommit)
    {
        Checkout = checkout;
        GitDirectory = gitDirectory;
        LocalRef = localRef;
        Commit = commit;
        BareRepository = bareRepository;
        RemoteRef = remoteRef;
        ObservedRemoteCommit = observedRemoteCommit;
    }

    public string Checkout { get; }
    public string LocalRef { get; }
    public string Commit { get; }
    public string BareRepository { get; }
    public string RemoteRef { get; }
    public string? ObservedRemoteCommit { get; }

    internal string GitDirectory { get; }
    private int _used;
    internal bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
}

/// <summary>
/// A local-filesystem-only publication step. Present the complete plan before
/// asking for consent; each plan permits one attempt, never a force or retry.
/// The final read precedes Git's own atomic fast-forward operation. It is not
/// an old-OID lease: movement to another ancestor just before Git connects
/// can still be a fast-forward.
/// </summary>
public sealed class GitLocalPublicationPush(ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    private static readonly IReadOnlyDictionary<string, string> GitEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_ALLOW_PROTOCOL"] = "file",
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_TERMINAL_PROMPT"] = "0"
    };

    public async Task<GitLocalPushPlan?> CaptureAsync(string checkout, string localBranch, string bareRepository,
        string remoteBranch, CancellationToken token = default)
    {
        if (_machine.IsRemote || !TryDirectory(checkout, out checkout) ||
            !TryDirectory(bareRepository, out bareRepository) ||
            string.IsNullOrWhiteSpace(localBranch) || string.IsNullOrWhiteSpace(remoteBranch))
            return null;

        var localRef = $"refs/heads/{localBranch}";
        var remoteRef = $"refs/heads/{remoteBranch}";
        foreach (var reference in new[] { localRef, remoteRef })
            if ((await Git(checkout, ["check-ref-format", reference], token)).ExitCode != 0)
                return null;

        if (await ReadCheckoutAsync(checkout, localRef, token) is not { } identity) return null;
        var remote = await ReadRemoteAsync(checkout, bareRepository, remoteRef, token);
        return remote.Success
            ? new(checkout, identity.GitDirectory, localRef, identity.Commit, bareRepository, remoteRef, remote.Commit)
            : null;
    }

    public async Task<GitLocalPushStatus> PushConfirmedAsync(GitLocalPushPlan plan, CancellationToken token = default)
    {
        if (_machine.IsRemote) return GitLocalPushStatus.ReadFailed;
        token.ThrowIfCancellationRequested();
        if (!plan.Consume()) return GitLocalPushStatus.ConfirmationUsed;

        var source = await ReadCheckoutAsync(plan.Checkout, plan.LocalRef, token);
        if (source is not { } identity || !_machine.SamePath(identity.GitDirectory, plan.GitDirectory) ||
            !SameCommit(identity.Commit, plan.Commit))
            return GitLocalPushStatus.CheckoutChanged;

        var current = await ReadRemoteAsync(plan.Checkout, plan.BareRepository, plan.RemoteRef, token);
        if (!current.Success) return GitLocalPushStatus.ReadFailed;
        if (!SameCommit(current.Commit, plan.ObservedRemoteCommit)) return GitLocalPushStatus.RemoteChanged;
        if (SameCommit(current.Commit, plan.Commit)) return GitLocalPushStatus.Verified;

        // Git handles its own hooks. An object ID and full ref keep the payload
        // immutable, and --no-follow-tags / --recurse-submodules=no keep it to one ref.
        // Do not set upstream, create a tracking configuration, or permit another transport.
        (int ExitCode, string StdOut, string StdErr) result;
        try
        {
            result = await Git(plan.Checkout, ["-c", "push.autoSetupRemote=false",
                "push", "--porcelain", "--no-follow-tags", "--recurse-submodules=no",
                "--", plan.BareRepository, $"{plan.Commit}:{plan.RemoteRef}"], token);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
        {
            // An interrupted transport can be ambiguous. No blind retry; only
            // report verification if direct Git observation proves the same ref.
            result = (-1, "", "");
        }

        var after = await ReadRemoteAsync(plan.Checkout, plan.BareRepository, plan.RemoteRef, token);
        if (!after.Success) return GitLocalPushStatus.PushUnconfirmed;
        if (SameCommit(after.Commit, plan.Commit)) return GitLocalPushStatus.Verified;
        if (!SameCommit(after.Commit, current.Commit)) return GitLocalPushStatus.RemoteChanged;
        return result.ExitCode > 0 ? GitLocalPushStatus.PushRejected : GitLocalPushStatus.PushUnconfirmed;
    }

    private async Task<(string GitDirectory, string Commit)?> ReadCheckoutAsync(string directory, string localRef, CancellationToken token)
    {
        if (!TryDirectory(directory, out directory)) return null;
        var root = await Line(directory, ["rev-parse", "--show-toplevel"], token);
        if (root is null || !_machine.SamePath(root, directory) ||
            await Line(directory, ["symbolic-ref", "--quiet", "HEAD"], token) != localRef)
            return null;
        var gitDirectory = await Line(directory, ["rev-parse", "--absolute-git-dir"], token);
        var commit = await Line(directory, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        return gitDirectory is not null && Path.IsPathFullyQualified(gitDirectory) && IsCommit(commit)
            ? (gitDirectory, commit!) : null;
    }

    private async Task<(bool Success, string? Commit)> ReadRemoteAsync(string checkout, string directory, string remoteRef,
        CancellationToken token)
    {
        if (!TryDirectory(directory, out directory)) return (false, null);
        // Do not let a normal or push-only URL rewrite substitute a
        // different endpoint. These queries read local configuration only.
        var rewrites = await Git(checkout, ["config", "-z", "--get-regexp", @"^url\..*\.pushinsteadof$"], token);
        if (rewrites.ExitCode is not (0 or 1) || rewrites.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Any(entry =>
            {
                var separator = entry.IndexOf('\n');
                return separator < 0 || directory.StartsWith(entry[(separator + 1)..], StringComparison.Ordinal);
            }) ||
            await Line(checkout, ["ls-remote", "--get-url", "--", directory], token) != directory ||
            await Line(directory, ["rev-parse", "--is-bare-repository"], token) != "true")
            return (false, null);
        var gitDirectory = await Line(directory, ["rev-parse", "--absolute-git-dir"], token);
        if (gitDirectory is null || !_machine.SamePath(gitDirectory, directory)) return (false, null);

        var output = await Git(directory, ["for-each-ref", "--format=%(refname)%09%(objectname)%09%(symref)", remoteRef], token);
        if (output.ExitCode != 0) return (false, null);
        var prefix = remoteRef + "\t";
        var exact = output.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).Select(line => line[prefix.Length..].TrimEnd('\r'))
            .ToArray();
        if (exact.Length == 0) return (true, null);
        // Only a direct branch is an unambiguous publication target. The last
        // field is empty for a direct ref, nonempty for a symbolic redirect.
        if (exact.Length != 1 || !exact[0].EndsWith('\t') || !IsCommit(exact[0][..^1]))
            return (false, null);
        return (true, exact[0][..^1]);
    }

    private async Task<string?> Line(string directory, string[] arguments, CancellationToken token)
    {
        var result = await Git(directory, arguments, token);
        var line = result.StdOut.TrimEnd('\r', '\n');
        return result.ExitCode == 0 && line.Length > 0 && !line.Any(char.IsControl) ? line : null;
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> Git(string directory, string[] arguments, CancellationToken token) =>
        _machine.RunAsync(directory, "git", arguments, token, environment: GitEnvironment);

    private static bool TryDirectory(string path, out string directory)
    {
        directory = "";
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path) ||
            OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        try
        {
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget is null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static bool IsCommit(string? value) => value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);
    private static bool SameCommit(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
