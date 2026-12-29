using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public sealed record GitDiffBaseReference(string? FullName, string Label)
{
    public bool IsDefault { get; init; }
}

public sealed record GitDefaultBranchDelta(string BaseLabel, bool IsDefaultBranch, int AheadCount)
{
    // No configured upstream: this is a local comparison, not a behind count.
    public bool HasUpstream => false;
    public int BehindCount => 0;
    public int AheadOfDefaultCount => IsDefaultBranch ? 0 : AheadCount;

    // Retain the actual ref chosen by ResolveConfiguredBaseAsync, never reconstruct
    // it from a display label or substitute a guessed default for a recorded base.
    internal (string Local, string Reference)? RecordedTrackingBase { get; init; }
}

public sealed record GitDiffSummary(int AddedLines, int RemovedLines, IReadOnlyList<GitChangedFile> Files);

public sealed record GitChangedFile(string Status, string RelativePath, int AddedLines, int RemovedLines);

public sealed record GitFileDiffLine(string LineNumber, string Marker, string Content)
{
    public GitDiffMissingNewline MissingNewline { get; init; }
}

/// <summary>Immutable Gitlink object IDs from two pinned trees, never from a working tree probe.</summary>
public sealed record GitDiffGitLinkRevisions(string? OldObject, string? NewObject);

public sealed record GitFileDiffEntry(
    string Status,
    string RelativePath,
    int AddedLines,
    int RemovedLines,
    IReadOnlyList<GitFileDiffLine> Lines)
{
    public bool PathIsWorkingDirectoryRelative { get; init; }
    public bool IsGitLink { get; init; }
    public GitDiffGitLinkRevisions? GitLinkRevisions { get; init; }
    // The source of a rename is display metadata only, never a preview route.
    public string? PreviousPath { get; init; }
    public bool? IsNowExecutable { get; init; }
    public bool IsBinary { get; init; }
    public bool OmitsDisplayedLines { get; init; }
    public bool LineCountsUnavailable { get; init; }
    // Complete original patch hunk receipts only; never inferred from display rows.
    public IReadOnlyList<GitDiffReviewHunk> ReviewHunks { get; init; } = Array.Empty<GitDiffReviewHunk>();
}

public sealed record GitWorkspaceFileDiffSnapshot(IReadOnlyList<GitFileDiffEntry> Entries, bool OmitsOversizedUntracked)
{
    public bool OmitsDisplayedLines => Entries.Any(entry => entry.OmitsDisplayedLines);
    public bool OmitsUntrackedFilesAtLimit { get; init; }
    public bool IsIncomplete { get; init; }
    public bool PatchesDeferred { get; init; }
    // Only a successful lossless local ordinary tracked patch may carry this receipt.
    public bool CapturedPatchCountsCoverPreview { get; init; }
    public bool UsesEmptyTree { get; init; }
    public string? BaselineObject { get; init; }
    public bool IsAvailable { get; init; } = true;
    public GitWorkspaceDiffCompletionMode? CompletionMode { get; init; }
}

public sealed record GitTrackingBranchStatus(string Label, int? Ahead, int? Behind);
public sealed record GitWorktreeEntry(string Path, string? Branch, string? HeadSha);
public sealed record GitCheckoutIdentity(string Repository, string RelativePath, string CheckoutRoot)
{
    // Remote-normalized Repository identifies UI groups, not a shared local checkout.
    public string? LocalCommonDirectory { get; init; }
}
internal sealed record GitWorktreeOwnership(string Root, string CommonDirectory, string Reference);
public sealed record GitBusyCheckout(string WorkingDirectory, string ThreadTitle)
{
    public string? ThreadId { get; init; }
    // Only an ordinary busy thread at its existing local base workspace
    // may own a freshly discovered child checkout, not a worktree or agent.
    public bool CanDiscoverChildRepositories { get; init; }
}
public sealed record GitBranchSwitchResult(bool Switched, string? Error = null, string? BlockingThreadTitle = null,
    bool WorkspaceChanged = false, bool LocalChangesWouldBeOverwritten = false)
{
    public int? ExitCode { get; init; }
    public int? StandardErrorByteLength { get; init; }
    public bool IndexLocked { get; init; }
    public bool UntrackedFilesWouldBeOverwritten { get; init; }
    public bool RemoteBranchCollision { get; init; }
    public string? SecondBlockingThreadTitle { get; init; }
}

public sealed partial class GitWorkspaceService(ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    public async Task<GitCheckoutIdentity?> ReadCheckoutIdentityAsync(string directory, CancellationToken ct = default)
    {
        try { return await ReadCheckoutIdentityCoreAsync(directory, ct); }
        catch (System.ComponentModel.Win32Exception error) when (IsMissingLocalGitProbe(error))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private async Task<GitCheckoutIdentity?> ReadCheckoutIdentityCoreAsync(string directory, CancellationToken ct)
    {
        if (!_machine.IsAbsolute(directory) || !await _machine.DirectoryExistsAsync(directory, ct)) return null;
        var (result, location, _) = await RunGitAsync(directory, ["rev-parse", "--show-toplevel", "--show-prefix"], ct);
        var lines = location.Split('\n');
        var root = lines[0].TrimEnd('\r');
        if (result != 0 || lines.Length < 2 || !_machine.IsAbsolute(root)) return null;
        var (remoteCode, configured, _) = await RunGitAsync(directory,
            ["config", "--local", "--no-includes", "--null", "--get-regexp", @"^remote\..*\.url$"], ct);
        var remote = remoteCode == 0 ? GitRepositoryKey.SelectConfiguredRemote(configured) : null;
        var identity = remote is null ? null : GitRepositoryKey.Normalize(remote);
        var localCommonDirectory = !_machine.IsRemote ? await GetCommonGitDirectoryAsync(directory, ct) : null;
        if (string.IsNullOrEmpty(identity))
        {
            var common = localCommonDirectory ?? (_machine.IsRemote
                ? await GetCommonGitDirectoryAsync(directory, ct) : null);
            identity = common ?? root;
            if (_machine.IsRemote) identity = $"{_machine.Host}:{identity}";
        }
        return new(identity, lines[1].TrimEnd('\r', '/'), root) { LocalCommonDirectory = localCommonDirectory };
    }

    public async Task<string?> GetRepositoryRootAsync(string workingDirectory, CancellationToken ct = default)
    {
        try
        {
            var (code, output, _) = await RunGitAsync(workingDirectory, ["rev-parse", "--show-toplevel"], ct);
            var root = output.TrimEnd('\r', '\n');
            return code == 0 && _machine.IsAbsolute(root) ? root : null;
        }
        catch (System.ComponentModel.Win32Exception error) when (IsMissingLocalGitProbe(error))
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    // ENOENT / ERROR_FILE_NOT_FOUND, plus Windows ERROR_PATH_NOT_FOUND.
    // Scope this to repository discovery: do not turn any Git write failure,
    // permission error or remote transport failure into "not a repository".
    private bool IsMissingLocalGitProbe(System.ComponentModel.Win32Exception error) => !_machine.IsRemote &&
        (error.NativeErrorCode == 2 || OperatingSystem.IsWindows() && error.NativeErrorCode == 3);

    public Task<GitBranchSwitchResult> SwitchBranchWhenIdleAsync(string directory, string branch,
        Func<IReadOnlyList<GitBusyCheckout>> readBusy, Func<bool> stillSelected, CancellationToken ct = default) =>
        SwitchBranchWhenIdleCoreAsync(directory, branch, null, readBusy, stillSelected, ct);

    public Task<GitBranchSwitchResult> SwitchRemoteBranchWhenIdleAsync(string directory, GitRemoteBranchChoice choice,
        Func<IReadOnlyList<GitBusyCheckout>> readBusy, Func<bool> stillSelected, CancellationToken ct = default) =>
        SwitchBranchWhenIdleCoreAsync(directory, choice.Branch, choice, readBusy, stillSelected, ct);

    private async Task<GitBranchSwitchResult> SwitchBranchWhenIdleCoreAsync(string directory, string branch,
        GitRemoteBranchChoice? remote, Func<IReadOnlyList<GitBusyCheckout>> readBusy, Func<bool> stillSelected, CancellationToken ct,
        Func<string, CancellationToken, Task<bool>>? beforeSwitch = null)
    {
        if (await GetRepositoryRootAsync(directory, ct) is not { } checkout)
            return new(false);
        var busy = readBusy().ToArray();
        async Task<bool> SharesCheckout(string path, CancellationToken token) =>
            _machine.IsAbsolute(path) && (_machine.SamePath(checkout, path) ||
                await GetRepositoryRootAsync(path, token) is { } root && _machine.SamePath(checkout, root));

        // Fresh discovery is only an extra refusal on the existing explicit
        // local branch switch. Remote/PR routes retain their old boundaries.
        async Task<GitFreshChildCheckoutGuard.Match> Discover(GitBusyCheckout owner, CancellationToken token) =>
            remote is null && beforeSwitch is null && !_machine.IsRemote && owner.CanDiscoverChildRepositories &&
            !string.IsNullOrEmpty(owner.ThreadId)
                ? await GitFreshChildCheckoutGuard.CheckAsync(owner.WorkingDirectory, checkout, token)
                : GitFreshChildCheckoutGuard.Match.None;

        for (var i = 0; i < busy.Length; i++)
        {
            var owner = busy[i];
            if (!await SharesCheckout(owner.WorkingDirectory, ct))
            {
                var discovered = await Discover(owner, ct);
                if (discovered == GitFreshChildCheckoutGuard.Match.Uncertain)
                    return new(false, WorkspaceChanged: true);
                if (discovered != GitFreshChildCheckoutGuard.Match.Owned) continue;
            }
            var refusal = new GitBranchSwitchResult(false, BlockingThreadTitle: owner.ThreadTitle);
            if (remote is not null || beforeSwitch is not null || _machine.IsRemote || string.IsNullOrEmpty(owner.ThreadId))
                return refusal;

            // A single owner already blocks the switch. Spend only a bounded extra read budget
            // to name a second owner, not a second folder of the same thread.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(1));
            var remaining = 16;
            try
            {
                for (var j = i + 1; j < busy.Length && remaining > 0; j++)
                {
                    var other = busy[j];
                    if (string.IsNullOrEmpty(other.ThreadId) || other.ThreadId == owner.ThreadId) continue;
                    remaining--;
                    if (!await SharesCheckout(other.WorkingDirectory, budget.Token) &&
                        await Discover(other, budget.Token) != GitFreshChildCheckoutGuard.Match.Owned) continue;
                    refusal = refusal with { SecondBlockingThreadTitle = other.ThreadTitle };
                    break;
                }
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested && !ct.IsCancellationRequested) { }
            catch (Exception probeError) when (probeError is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            ct.ThrowIfCancellationRequested();
            return stillSelected() && busy.SequenceEqual(readBusy()) ? refusal : new(false, WorkspaceChanged: true);
        }
        // checkout also accepts paths. After a branch disappears from the
        // dropdown, the same string must never restore an edited file.
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.StartsWith("@{", StringComparison.Ordinal))
            return new(false);
        var target = remote is null ? new[] { "--", branch } : await ObserveRemoteSwitchArgumentsAsync(checkout, remote, ct);
        if (beforeSwitch is not null && !await beforeSwitch(checkout, ct))
            return new(false);
        // An ignore file or child checkout may have changed during the first
        // observations. Recheck only the same exact target and busy roots.
        foreach (var owner in busy)
        {
            var discovery = await Discover(owner, ct);
            if (discovery != GitFreshChildCheckoutGuard.Match.None)
                return discovery == GitFreshChildCheckoutGuard.Match.Owned && stillSelected() && busy.SequenceEqual(readBusy())
                    ? new(false, BlockingThreadTitle: owner.ThreadTitle)
                    : new(false, WorkspaceChanged: true);
        }
        // Recheck ownership after all asynchronous reads, right before Git.
        if (!stillSelected() || !busy.SequenceEqual(readBusy()))
            return new(false, WorkspaceChanged: true);
        if (target is null) return new(false, WorkspaceChanged: true);
        if (target.Length == 0) return new(false) { RemoteBranchCollision = true };
        var environment = new Dictionary<string, string> { ["LC_ALL"] = "C", ["LANGUAGE"] = "C" };
        if (remote is not null || beforeSwitch is not null)
        {
            environment["GIT_NO_LAZY_FETCH"] = "1";
            environment["GIT_ALLOW_PROTOCOL"] = "";
        }
        if (beforeSwitch is not null) environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        var (code, _, error) = await _machine.RunAsync(directory, "git",
            ["switch", "--no-guess", "--no-overwrite-ignore", .. target], ct, environment: environment);
        if (code == 0) return new(true) { ExitCode = beforeSwitch is null ? null : code };
        // Keep only structured recovery information. Git's text can
        // include user paths, arguments and arbitrary hook diagnostics.
        var diagnosticLines = error.Split('\n');
        var untrackedWouldBeOverwritten = diagnosticLines.Any(line =>
            line.StartsWith("error: The following untracked working tree files would be overwritten by checkout:", StringComparison.Ordinal));
        var wouldOverwrite = untrackedWouldBeOverwritten || diagnosticLines.Any(line =>
            line.StartsWith("error: Your local changes to the following files would be overwritten by checkout:", StringComparison.Ordinal));
        var indexLocked = false;
        if (!_machine.IsRemote && code == 128 && GitIndexLockDiagnostic.MightDescribe(error) && stillSelected())
        {
            // In a linked worktree this is not the common Git directory. Read
            // only Git's exact worktree-scoped index path; never touch its lock.
            var index = await RunGitAsync(checkout, ["rev-parse", "--path-format=absolute", "--git-path", "index"], ct);
            var absoluteIndex = index.StdOut.TrimEnd('\r', '\n');
            if (index.ExitCode == 0 && absoluteIndex.Length is > 0 and < 4096 && !absoluteIndex.Any(char.IsControl))
                indexLocked = stillSelected() && GitIndexLockDiagnostic.Describe(code, error, absoluteIndex + ".lock") is not null;
        }
        return new(false, LocalChangesWouldBeOverwritten: wouldOverwrite)
        {
            IndexLocked = indexLocked,
            UntrackedFilesWouldBeOverwritten = untrackedWouldBeOverwritten,
            ExitCode = code,
            StandardErrorByteLength = System.Text.Encoding.UTF8.GetByteCount(error)
        };
    }

    internal async Task<string?> GetCommonGitDirectoryAsync(string directory, CancellationToken token)
    {
        var (code, output, _) = await RunGitAsync(directory, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        var path = output.TrimEnd('\r', '\n');
        return code == 0 && !path.Contains('\n') && !path.Contains('\r') && _machine.IsAbsolute(path) ? path : null;
    }

    internal async Task<GitWorktreeOwnership?> ReadWorktreeOwnershipAsync(string directory, CancellationToken token)
    {
        var (code, output, _) = await RunGitAsync(directory,
            ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir", "--symbolic-full-name", "HEAD"], token);
        var lines = output.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        return code == 0 && lines.Length == 3 && _machine.IsAbsolute(lines[0]) && _machine.IsAbsolute(lines[1]) &&
            lines[2].StartsWith("refs/heads/", StringComparison.Ordinal)
            ? new(lines[0], lines[1], lines[2]) : null;
    }

    public async Task<bool> IsCheckoutRootAsync(string directory, string expectedRoot, CancellationToken ct = default) =>
        _machine.IsAbsolute(directory) && _machine.IsAbsolute(expectedRoot) &&
        _machine.PathComparer.Equals(expectedRoot, await GetRepositoryRootAsync(directory, ct));

    public async Task<string?> GetRepositoryPrefixAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, output, _) = await RunGitAsync(workingDirectory, ["rev-parse", "--show-prefix"], ct);
        return code == 0 ? output.TrimEnd('\r', '\n', '/') : null;
    }

    public async Task<string?> GetCurrentBranchAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, _) = await RunGitAsync(workingDirectory, ["rev-parse", "--abbrev-ref", "HEAD"], ct);
        if (code == 0) return stdout.Trim();
        // Before the first commit HEAD has a branch name but no commit to resolve.
        const string heads = "refs/heads/";
        var (symbolicCode, symbolicOutput, _) = await RunGitAsync(workingDirectory, ["symbolic-ref", "--quiet", "HEAD"], ct);
        var reference = symbolicOutput.TrimEnd('\r', '\n');
        return symbolicCode == 0 && reference.StartsWith(heads, StringComparison.Ordinal) &&
            reference.Length > heads.Length && !reference.Any(char.IsControl) ? reference[heads.Length..] : null;
    }

    public async Task<IReadOnlyList<string>> ListLocalBranchesAsync(string workingDirectory, CancellationToken ct = default)
    {
        // Use the same project-bound Git environment as current-branch and diff reads.
        const string heads = "refs/heads/";
        var (code, output, _) = await RunGitAsync(workingDirectory,
            ["for-each-ref", "--format=%(refname)", heads], ct);
        return code == 0 ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith(heads, StringComparison.Ordinal) && line.Length > heads.Length)
            .Select(line => line[heads.Length..]).ToArray() : [];
    }

    public async Task<IReadOnlyList<GitDiffBaseReference>> ListDiffBaseReferencesAsync(string workingDirectory,
        CancellationToken ct = default)
    {
        var refs = await ReadComparisonRefsAsync(workingDirectory, ct);
        return refs.Choices;
    }

    // A scheduled worktree defaults only from the verified local ref namespace.
    // Do not inspect a network remote, or assume the currently checked-out branch is the default.
    public async Task<string?> ReadScheduledWorktreeDefaultAsync(string directory, CancellationToken token = default)
    {
        if (_machine.IsRemote) return null;
        const string heads = "refs/heads/";
        const string remotes = "refs/remotes/";
        const string origin = remotes + "origin/";
        var environment = new Dictionary<string, string>
        {
            ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_NO_REPLACE_OBJECTS"] = "1"
        };
        try
        {
            var result = await _machine.RunBoundedLocalUtf8Async(directory, "git",
                ["-c", "core.hooksPath=/dev/null", "for-each-ref", "--sort=refname",
                    "--format=%(refname)%09%(symref)", heads, origin],
                64 * 1024, 16 * 1024, token, environment);
            if (result.ExitCode != 0) return null;
            string? originHead = null;
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.TrimEnd('\r').Split('\t');
                if (fields.Length != 2 || fields.Any(field => field.Any(char.IsControl))) return null;
                if (fields[1].Length > 0)
                {
                    if (fields[0] == origin + "HEAD" && fields[1].StartsWith(origin, StringComparison.Ordinal))
                        originHead = fields[1];
                    continue;
                }
                if ((fields[0].StartsWith(heads, StringComparison.Ordinal) ||
                     fields[0].StartsWith(origin, StringComparison.Ordinal)) && fields[0].Length <= 512)
                    refs.Add(fields[0]);
            }
            string[] priority = [originHead ?? "", heads + "main", origin + "main", heads + "master", origin + "master"];
            foreach (var choice in priority.Distinct(StringComparer.Ordinal))
            {
                if (!refs.Contains(choice)) continue;
                var verified = await _machine.RunBoundedLocalUtf8Async(directory, "git",
                    ["-c", "core.hooksPath=/dev/null", "rev-parse", "--verify", "--end-of-options", choice + "^{commit}"],
                    1024, 4096, token, environment);
                if (verified.ExitCode == 0 && verified.StdOut.TrimEnd('\r', '\n') is { Length: 40 or 64 } hash &&
                    hash.All(char.IsAsciiHexDigit))
                    return choice.StartsWith(heads, StringComparison.Ordinal) ? choice[heads.Length..] : choice;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            System.Text.DecoderFallbackException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    public async Task<GitDefaultBranchDelta?> GetNoUpstreamDefaultDeltaAsync(
        string workingDirectory, string branch, CancellationToken ct = default)
    {
        const string heads = "refs/heads/";
        if (string.IsNullOrWhiteSpace(branch) || branch.Any(char.IsControl) ||
            await GetTrackingBranchAsync(workingDirectory, branch, ct) is not null) return null;
        var refs = await ReadComparisonRefsAsync(workingDirectory, ct);
        var current = heads + branch;
        if (!refs.Choices.Any(choice => choice.FullName == current)) return null;
        var branchIsDefault = refs.Choices.Any(choice => choice.FullName == current && choice.IsDefault);
        var config = await ReadChangesBaseConfigAsync(workingDirectory, branch, ct);
        var recorded = await ResolveConfiguredBaseAsync(workingDirectory, config, refs.Choices, refs.PrimaryRemote, ct);
        var basis = recorded ?? FindDefaultComparisonBase(refs.Choices, refs.PrimaryRemote, refs.DefaultRemote, branch);
        if (basis?.FullName is not { } baseRef) return null;
        if (baseRef == current || branchIsDefault) return new(basis.Label, branchIsDefault, 0);

        var count = await RunReadOnlyComparisonAsync(workingDirectory,
            ["rev-list", "--count", "--end-of-options", baseRef + ".." + current, "--"], ct);
        if (count.ExitCode != 0 || !int.TryParse(count.StdOut.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var ahead)) return null;
        return new(basis.Label, false, ahead)
        {
            RecordedTrackingBase = config is [("t3-merge-base", var local)] && !local.Contains('/') &&
                recorded?.FullName is { } exact && exact.StartsWith("refs/remotes/", StringComparison.Ordinal)
                ? (local, exact) : null
        };
    }

    public async Task<GitDiffBaseReference?> GetConfiguredChangesBaseAsync(string directory, CancellationToken token = default)
    {
        if (await GetCurrentBranchAsync(directory, token) is not { Length: > 0 } branch || branch.Any(char.IsControl))
            return null;
        var config = await ReadChangesBaseConfigAsync(directory, branch, token);
        // No configured override means the ordinary HEAD diff can load
        // without building the ref inventory that belongs to the picker.
        if (config.Count == 0) return null;
        var refs = await ReadComparisonRefsAsync(directory, token);
        var selected = await ResolveConfiguredBaseAsync(directory, config, refs.Choices, refs.PrimaryRemote, token);
        return selected ?? FindDefaultComparisonBase(refs.Choices, refs.PrimaryRemote, refs.DefaultRemote, branch);
    }

    public async Task<GitDiffBaseReference?> GetAutomaticChangesBaseAsync(string directory, CancellationToken token = default)
    {
        if (await GetCurrentBranchAsync(directory, token) is not { Length: > 0 } branch || branch.Any(char.IsControl))
            return null;
        var config = await ReadChangesBaseConfigAsync(directory, branch, token);
        if (config.Count > 0)
        {
            var refs = await ReadComparisonRefsAsync(directory, token);
            return await ResolveConfiguredBaseAsync(directory, config, refs.Choices, refs.PrimaryRemote, token) ??
                FindDefaultComparisonBase(refs.Choices, refs.PrimaryRemote, refs.DefaultRemote, branch);
        }

        // A default checkout compares with its saved remote copy, if one exists.
        // An ordinary topic branch still uses HEAD unless manually configured.
        // Do not build a branch inventory or contact any remote.
        var names = await RunReadOnlyComparisonAsync(directory, ["remote"], token);
        var remotes = names.ExitCode == 0 ? names.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.TrimEnd('\r')).Where(name => name.Length > 0 && !name.Any(char.IsControl)).ToArray() : [];
        var primary = remotes.Contains("origin", StringComparer.Ordinal) ? "origin" : remotes.FirstOrDefault();
        if (primary is null) return null;
        var prefix = $"refs/remotes/{primary}/";
        var candidate = prefix + branch;
        var configuredDefault = await RunReadOnlyComparisonAsync(directory,
            ["symbolic-ref", "--quiet", prefix + "HEAD"], token);
        if (configuredDefault.ExitCode == 0)
        {
            if (!string.Equals(configuredDefault.StdOut.TrimEnd('\r', '\n'), candidate, StringComparison.Ordinal))
                return null;
        }
        else
        {
            if (branch != "main" && (branch != "master" || await HasRefAsync("refs/heads/main"))) return null;
        }
        return await HasRefAsync(candidate) ? new GitDiffBaseReference(candidate, primary + "/" + branch) { IsDefault = true } : null;

        async Task<bool> HasRefAsync(string reference) => (await RunReadOnlyComparisonAsync(directory,
            ["show-ref", "--verify", "--quiet", "--", reference], token)).ExitCode == 0;
    }

    private async Task<List<(string Key, string Value)>> ReadChangesBaseConfigAsync(string directory, string branch, CancellationToken token)
    {
        var config = new List<(string Key, string Value)>(3);
        foreach (var key in new[] { "t3-merge-base-ref", "t3-merge-base", "gh-merge-base" })
        {
            var configured = await RunReadOnlyComparisonAsync(directory, ["config", "--get", $"branch.{branch}.{key}"], token);
            if (configured.ExitCode == 0) config.Add((key, configured.StdOut.TrimEnd('\r', '\n')));
        }
        return config;
    }

    private async Task<GitDiffBaseReference?> ResolveConfiguredBaseAsync(string directory,
        IReadOnlyList<(string Key, string Value)> config, IReadOnlyList<GitDiffBaseReference> choices, string? remote, CancellationToken token)
    {
        const string heads = "refs/heads/";
        const string remotes = "refs/remotes/";
        GitDiffBaseReference? Find(string full) => choices.FirstOrDefault(choice => choice.FullName == full);
        foreach (var (key, value) in config)
        {
            if (key == "t3-merge-base-ref")
            {
                if ((value.StartsWith(heads, StringComparison.Ordinal) || value.StartsWith(remotes, StringComparison.Ordinal)) &&
                    Find(value) is { } exactRef)
                    return exactRef;
                // The exact setting can outlive a removed ref. Its typed value
                // must not mask the branch's still-valid older base setting.
                continue;
            }
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return null;
            if (value.StartsWith("refs/", StringComparison.Ordinal))
            {
                var exact = Find(value);
                return key == "gh-merge-base" && exact is not null ? exact with { Label = value } : exact;
            }
            if (value.Contains('/')) return Find(heads + value) ?? Find(remotes + value);
            var tracking = await GetTrackingBranchAsync(directory, value, token);
            return (tracking is null ? null : Find(remotes + tracking)) ??
                (remote is null ? null : Find(remotes + remote + "/" + value)) ?? Find(heads + value);
        }
        return null;
    }

    private static GitDiffBaseReference? FindDefaultComparisonBase(IReadOnlyList<GitDiffBaseReference> choices,
        string? remote, string? defaultRemote, string branch)
    {
        GitDiffBaseReference? Find(string? full) => choices.FirstOrDefault(choice => full is not null && choice.FullName == full);
        return Find(defaultRemote) ??
            new[] { "main", "master" }.Where(name => name != branch)
                .Select(name => (remote is null ? null : Find("refs/remotes/" + remote + "/" + name)) ?? Find("refs/heads/" + name))
                .FirstOrDefault(choice => choice is not null);
    }

    private async Task<(IReadOnlyList<GitDiffBaseReference> Choices, string? PrimaryRemote, string? DefaultRemote)>
        ReadComparisonRefsAsync(string directory, CancellationToken ct)
    {
        const string heads = "refs/heads/";
        const string remotes = "refs/remotes/";
        var refs = await RunReadOnlyComparisonAsync(directory,
            ["for-each-ref", "--format=%(refname)%09%(symref)", heads, remotes], ct);
        if (refs.ExitCode != 0) return ([], null, null);
        var names = await RunReadOnlyComparisonAsync(directory, ["remote"], ct);
        var remotesList = names.ExitCode == 0 ? names.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.TrimEnd('\r')).Where(name => !name.Any(char.IsControl)).ToArray() : [];
        var primary = remotesList.Contains("origin", StringComparer.Ordinal) ? "origin" : remotesList.FirstOrDefault();
        var primaryPrefix = primary is null ? null : remotes + primary + "/";
        string? defaultRemote = null;
        var choices = new List<GitDiffBaseReference>();
        foreach (var raw in refs.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.TrimEnd('\r').Split('\t');
            if (parts.Length != 2 || parts.Any(part => part.Any(char.IsControl))) continue;
            if (parts[1].Length > 0)
            {
                if (primaryPrefix is not null && parts[0] == primaryPrefix + "HEAD" &&
                    parts[1].StartsWith(primaryPrefix, StringComparison.Ordinal))
                    defaultRemote = parts[1];
                continue;
            }
            var prefix = parts[0].StartsWith(heads, StringComparison.Ordinal) ? heads :
                parts[0].StartsWith(remotes, StringComparison.Ordinal) ? remotes : "";
            if (prefix.Length != 0 && parts[0].Length > prefix.Length)
                choices.Add(new(parts[0], parts[0][prefix.Length..]));
        }
        if (!choices.Any(choice => choice.FullName == defaultRemote)) defaultRemote = null;
        var localDefault = defaultRemote is not null ? heads + defaultRemote[primaryPrefix!.Length..] :
            choices.Any(choice => choice.FullName == heads + "main") ? heads + "main" : heads + "master";
        return (choices.Select(choice => choice with
        {
            IsDefault = choice.FullName == defaultRemote || choice.FullName == localDefault
        }).ToArray(), primary, defaultRemote);
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> RunReadOnlyComparisonAsync(
        string workingDirectory, string[] args, CancellationToken ct) =>
        _machine.RunAsync(workingDirectory, "git", args, ct, environment: new Dictionary<string, string>
        {
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = "",
            ["GIT_NO_REPLACE_OBJECTS"] = "1"
        });

    public async Task<string?> GetTrackingBranchAsync(string workingDirectory, string branch, CancellationToken ct = default) =>
        (await ReadTrackingBranchAsync(workingDirectory, branch, includeCounts: false, ct))?.Label;

    // Counts describe the locally observed tracking ref, not the current state of the remote.
    public Task<GitTrackingBranchStatus?> GetTrackingBranchStatusAsync(
        string workingDirectory, string branch, CancellationToken ct = default) =>
        ReadTrackingBranchAsync(workingDirectory, branch, includeCounts: true, ct);

    private async Task<GitTrackingBranchStatus?> ReadTrackingBranchAsync(
        string workingDirectory, string branch, bool includeCounts, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.Any(char.IsControl)) return null;
        var localRef = "refs/heads/" + branch;
        var environment = new Dictionary<string, string>
        {
            ["LC_ALL"] = "C",
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = ""
        };
        const string fields = "--format=%(refname)%09%(upstream)%09%(upstream:short)";
        var (code, stdout, _) = await _machine.RunAsync(workingDirectory, "git",
            ["for-each-ref", includeCounts ? fields + "%09%(upstream:track,nobracket)" : fields, localRef],
            ct, environment: environment);
        if (code != 0)
            return includeCounts ? await ReadTrackingBranchAsync(workingDirectory, branch, includeCounts: false, ct) : null;
        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var columns = line.TrimEnd('\r').Split('\t');
            if (columns.Length != (includeCounts ? 4 : 3) || columns[0] != localRef) continue;
            var reference = columns[1];
            if (reference.Any(char.IsControl)) return null;
            string? label = null;
            foreach (var prefix in new[] { "refs/remotes/", "refs/heads/" })
                if (reference.StartsWith(prefix, StringComparison.Ordinal) && reference.Length > prefix.Length)
                    label = reference[prefix.Length..];
            // An explicit fetch refspec can track a ref outside refs/remotes.
            // Ask Git for an unambiguous display name rather than assuming
            // that a configured upstream has to live in either common namespace.
            if (label is null && reference.StartsWith("refs/", StringComparison.Ordinal) &&
                columns[2] is { Length: > 0 } shortReference && !shortReference.Any(char.IsControl))
                label = shortReference;
            if (label is null) return null;
            if (!includeCounts) return new(label, null, null);
            if (columns[3].Length == 0) return new(label, 0, 0);
            int? ahead = null, behind = null;
            foreach (var count in columns[3].Split(", ", StringSplitOptions.None))
            {
                var separator = count.IndexOf(' ');
                if (separator < 0 || !int.TryParse(count.AsSpan(separator + 1),
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
                    return new(label, null, null);
                if (count.AsSpan(0, separator).SequenceEqual("ahead") && ahead is null) ahead = value;
                else if (count.AsSpan(0, separator).SequenceEqual("behind") && behind is null) behind = value;
                else return new(label, null, null);
            }
            return new(label, ahead ?? 0, behind ?? 0);
        }

        // for-each-ref cannot return tracking metadata for a symbolic HEAD
        // that has a branch name and config but no first commit.
        return await ReadUnbornTrackingAsync(workingDirectory, localRef, ct);
    }

    private async Task<GitTrackingBranchStatus?> ReadUnbornTrackingAsync(string directory, string localRef,
        CancellationToken token)
    {
        async Task<bool> IsStillUnbornAsync()
        {
            var head = await RunReadOnlyComparisonAsync(directory, ["symbolic-ref", "--quiet", "HEAD"], token);
            return head.ExitCode == 0 && head.StdOut.TrimEnd('\r', '\n') == localRef &&
                (await RunReadOnlyComparisonAsync(directory, ["show-ref", "--verify", "--quiet", localRef], token)).ExitCode == 1;
        }

        if (!await IsStillUnbornAsync()) return null;
        // Resolve Git's actual upstream mapping, including non-origin and
        // custom fetch refspecs; never guess from the local branch name.
        var tracked = await RunReadOnlyComparisonAsync(directory,
            ["rev-parse", "--symbolic-full-name", "--verify", "--quiet", "--end-of-options", "@{upstream}"], token);
        var reference = tracked.StdOut.TrimEnd('\r', '\n');
        if (tracked.ExitCode != 0 || !reference.StartsWith("refs/", StringComparison.Ordinal) ||
            reference.Any(char.IsControl) || !await IsStillUnbornAsync()) return null;
        foreach (var prefix in new[] { "refs/remotes/", "refs/heads/" })
            if (reference.StartsWith(prefix, StringComparison.Ordinal) && reference.Length > prefix.Length)
                return new(reference[prefix.Length..], null, null);
        return reference.Length > "refs/".Length ? new(reference, null, null) : null;
    }

    public async Task<GitDiffSummary> GetDiffSummaryAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, _, _, _) = await ReadDiffFromHeadAsync(workingDirectory,
            ["diff", "--numstat", "--no-ext-diff", "--no-textconv"], [], ct);
        if (code != 0)
            return new GitDiffSummary(0, 0, []);

        var files = new List<GitChangedFile>();
        var totalAdded = 0;
        var totalRemoved = 0;

        foreach (var rawLine in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawLine.Split('\t');
            if (parts.Length < 3) continue;
            var added = int.TryParse(parts[0], out var a) ? a : 0;
            var removed = int.TryParse(parts[1], out var r) ? r : 0;
            totalAdded += added;
            totalRemoved += removed;
            files.Add(new GitChangedFile("M", parts[2], added, removed));
        }

        return new GitDiffSummary(totalAdded, totalRemoved, files);
    }

    public async Task<IReadOnlyList<string>> ListWorkspaceFilesAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout, error) = await RunGitAsync(workingDirectory,
            ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], ct);
        if (code != 0)
            throw new IOException(error.Trim());

        return stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    public async Task<string> GetUnifiedDiffAsync(string workingDirectory, string? relativePath = null, CancellationToken ct = default) =>
        (await ReadUnifiedDiffAsync(workingDirectory, relativePath, repositoryRelative: false, ct)).Patch;

    private async Task<(string Patch, bool UsesEmptyTree, bool IsAvailable, string? Baseline)> ReadUnifiedDiffAsync(
        string workingDirectory, string? relativePath, bool repositoryRelative, CancellationToken ct, string? diffBaseReference = null)
    {
        // Blank context must still carry its diff marker so native line numbers do not drift.
        // A read-only patch must not refresh the index stat cache: GIT_OPTIONAL_LOCKS=0
        // alone does not prevent git diff from doing so after a same-byte restore.
        string[] baseArgs = ["--literal-pathspecs", "-c", "core.quotepath=false", "-c", "diff.suppressBlankEmpty=false",
            "-c", "diff.autoRefreshIndex=false",
            "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--find-renames",
            "--src-prefix=a/", "--dst-prefix=b/", .. (repositoryRelative ? new[] { "--no-relative" } : Array.Empty<string>())];
        if (diffBaseReference is not null)
        {
            if (!(diffBaseReference.StartsWith("refs/heads/", StringComparison.Ordinal) ||
                  diffBaseReference.StartsWith("refs/remotes/", StringComparison.Ordinal)) ||
                diffBaseReference.Any(char.IsControl)) return ("", false, false, null);
            var env = new Dictionary<string, string> { ["LC_ALL"] = "C", ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_NO_LAZY_FETCH"] = "1",
                ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_NO_REPLACE_OBJECTS"] = "1" };
            Task<(int ExitCode, string StdOut, string StdErr)> Git(string[] args) =>
                _machine.RunAsync(workingDirectory, "git", args, ct, environment: env);
            var exact = await Git(["check-ref-format", diffBaseReference]);
            if (exact.ExitCode != 0) return ("", false, false, null);
            var resolved = await Git(["rev-parse", "--verify", "--end-of-options", diffBaseReference + "^{commit}"]);
            var tip = resolved.StdOut.TrimEnd('\r', '\n');
            if (resolved.ExitCode != 0 || !IsObjectId(tip)) return ("", false, false, null);
            var merge = await Git(["merge-base", "HEAD", tip]);
            var baseline = merge.StdOut.TrimEnd('\r', '\n');
            if (merge.ExitCode != 0 || !IsObjectId(baseline)) return ("", false, false, null);
            var compared = await ReadPatchOutputAsync(workingDirectory,
                [.. baseArgs, baseline, "--", .. (relativePath is null ? Array.Empty<string>() : new[] { relativePath })], env, ct);
            return (compared.StdOut, false, compared.ExitCode == 0, baseline);

            static bool IsObjectId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);
        }

        var (code, stdout, _, usesEmptyTree, baselineObject) = await ReadDiffFromHeadAsync(workingDirectory, baseArgs,
            relativePath is null ? [] : [relativePath], ct, isPatch: true);
        return (stdout, usesEmptyTree, code == 0, baselineObject);
    }

    private async Task<(int ExitCode, string StdOut, string StdErr, bool UsesEmptyTree, string? Baseline)> ReadDiffFromHeadAsync(string directory,
        string[] options, string[] paths, CancellationToken ct, bool isPatch = false, bool isMetadata = false,
        bool pinLocalMetadataHead = false)
    {
        var environment = new Dictionary<string, string> { ["LC_ALL"] = "C", ["GIT_OPTIONAL_LOCKS"] = "0" };
        if (isPatch || isMetadata)
        {
            environment["GIT_NO_LAZY_FETCH"] = "1";
            environment["GIT_ALLOW_PROTOCOL"] = "";
            environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        }
        Task<(int ExitCode, string StdOut, string StdErr)> Git(string[] args, string? input = null) =>
            _machine.RunAsync(directory, "git", args, ct, input, environment);
        async Task<(int ExitCode, string StdOut, string StdErr, bool UsesEmptyTree, string? Baseline)> Diff(
            string baseline, bool usesEmptyTree = false)
        {
            string[] args = [.. options, baseline, "--", .. paths];
            var (code, output, error) = isPatch ? await ReadPatchOutputAsync(directory, args, environment, ct)
                : isMetadata ? await _machine.RunLosslessLocalOutputAsync(directory, "git", args, ct, environment, 2 * 1024 * 1024)
                : await Git(args);
            return (code, output, error, code == 0 && usesEmptyTree,
                !usesEmptyTree && IsFullObjectId(baseline) ? baseline : null);
        }

        async Task<string?> Head()
        {
            // A local metadata-only consumer can pin a full ASCII object ID
            // even through a string command adapter. Filename decoding stays
            // subject to the separate lossless-output boundary.
            if (!(isPatch || isMetadata) || !(_machine.SupportsLosslessLocalOutput ||
                (pinLocalMetadataHead && !_machine.IsRemote))) return "HEAD";
            var (code, output, _) = await Git(["rev-parse", "--verify", "--quiet", "HEAD^{commit}"]);
            var sha = output.TrimEnd('\r', '\n');
            return code == 0 && IsFullObjectId(sha) ? sha : pinLocalMetadataHead ? null : "HEAD";
        }

        var head = await Head() is { } pinned ? await Diff(pinned) :
            (ExitCode: -1, StdOut: "", StdErr: "", UsesEmptyTree: false, Baseline: (string?)null);
        if (head.ExitCode == 0) return head;
        // An unborn branch has staged files but no HEAD tree. Generate the
        // empty tree's ID without writing an object, in the repo's own format.
        if (await ReadUnbornBranchAsync() is not { } branch) return head;
        var empty = await Git(["hash-object", "-t", "tree", "--stdin"], "");
        var tree = empty.StdOut.TrimEnd('\r', '\n');
        if (empty.ExitCode != 0 || tree.Length is not (40 or 64) || !tree.All(char.IsAsciiHexDigit))
            return head;
        var preview = await Diff(tree, usesEmptyTree: true);
        if (await ReadUnbornBranchAsync() == branch) return preview;
        return await Head() is { } current ? await Diff(current) : head;

        async Task<string?> ReadUnbornBranchAsync()
        {
            var symbolic = await Git(["symbolic-ref", "--quiet", "HEAD"]);
            var reference = symbolic.StdOut.TrimEnd('\r', '\n');
            if (symbolic.ExitCode != 0 || !reference.StartsWith("refs/heads/", StringComparison.Ordinal) ||
                reference.Any(char.IsControl)) return null;
            var existing = await Git(["show-ref", "--verify", "--quiet", reference]);
            return existing.ExitCode == 1 ? reference : null;
        }
    }

    public async Task<IReadOnlyList<GitFileDiffEntry>> GetWorkspaceFileDiffsAsync(string workingDirectory, CancellationToken ct = default) =>
        (await GetWorkspaceFileDiffSnapshotAsync(workingDirectory, ct)).Entries;

    public Task<GitWorkspaceFileDiffSnapshot> GetWorkspaceFileDiffSnapshotAsync(string workingDirectory, CancellationToken ct = default) =>
        GetWorkspaceFileDiffSnapshotAsync(workingDirectory, diffBaseReference: null, ct);

    public Task<GitWorkspaceFileDiffSnapshot> GetWorkspaceFileDiffSnapshotAsync(string workingDirectory,
        string? diffBaseReference, CancellationToken ct) =>
        GetWorkspaceFileDiffSnapshotAsync(workingDirectory, diffBaseReference, null, ct);

    // An early passive snapshot never certifies untracked discovery or authorizes actions on old rows.
    public async Task<GitWorkspaceFileDiffSnapshot> GetWorkspaceFileDiffSnapshotAsync(string workingDirectory,
        string? diffBaseReference, Action<GitWorkspaceFileDiffSnapshot>? publishTracked, CancellationToken ct)
    {
        var start = await BeginWorkspaceFileDiffAsync(workingDirectory, diffBaseReference, metadataOnly: false, ct);
        if (start.CompletionToken is not { } completion) return start.Tracked;
        publishTracked?.Invoke(start.Tracked);
        return await completion.CompleteAsync(completionDelta: false, ct);
    }

    public async Task<GitWorkspaceDiffStart> BeginWorkspaceFileDiffAsync(string workingDirectory,
        string? diffBaseReference, bool metadataOnly, CancellationToken ct = default)
    {
        if (metadataOnly && diffBaseReference is not null)
            throw new ArgumentException("Tracked metadata completion expects the working tree baseline.", nameof(diffBaseReference));
        GitWorkspaceFileDiffSnapshot tracked;
        if (metadataOnly)
            tracked = await GetTrackedWorkingTreeDiffAsync(workingDirectory, null, metadataOnly: true, ct);
        else
        {
            var (raw, empty, available, baseline) = await ReadUnifiedDiffAsync(workingDirectory, null, repositoryRelative: true, ct, diffBaseReference);
            if (!available) return new(new([], false) { IsAvailable = false }, null);
            var rows = new List<GitFileDiffEntry>();
            ParseMultiFileUnifiedDiff(raw, rows);
            tracked = new(rows.AsReadOnly(), false)
            {
                UsesEmptyTree = empty, BaselineObject = baseline, IsIncomplete = true,
                CapturedPatchCountsCoverPreview = _machine.SupportsLosslessLocalOutput &&
                    !empty && baseline is not null && GitCapturedPatchCounts.CoversClippedPreview(raw, rows)
            };
        }
        ct.ThrowIfCancellationRequested();
        if (!tracked.IsAvailable) return new(tracked, null);
        tracked = tracked with { Entries = Array.AsReadOnly(tracked.Entries.ToArray()) };
        return new(tracked, new GitWorkspaceDiffCompletion(Complete));

        async Task<GitWorkspaceFileDiffSnapshot> Complete(bool delta, CancellationToken token)
        {
            ct.ThrowIfCancellationRequested();
            if (ct == token)
                return await ScanUntrackedWorkspaceDiffAsync(workingDirectory, tracked, delta, token);
            using var scan = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            return await ScanUntrackedWorkspaceDiffAsync(workingDirectory, tracked, delta, scan.Token);
        }
    }

    private async Task<GitWorkspaceFileDiffSnapshot> ScanUntrackedWorkspaceDiffAsync(string workingDirectory,
        GitWorkspaceFileDiffSnapshot tracked, bool completionDelta, CancellationToken ct)
    {
        const long reviewUntrackedMaxBytes = 256L * 1024 * 1024;
        const int reviewFileLimit = 120;
        var omitsOversizedUntracked = false;
        var omitsUntrackedFilesAtLimit = false;
        var entries = new List<GitFileDiffEntry>(tracked.Entries);
        var wroteRename = false;

        // Also include untracked workspace files (matching T3 Diff's green [+] files).
        var (untrackedCode, untrackedOut, _) = await RunGitAsync(workingDirectory,
            ["ls-files", "--others", "--exclude-standard", "-z"], ct);
        if (untrackedCode == 0 && untrackedOut.Length != 0)
        {
            // The parsed patch is repository-relative; ls-files emits names relative to
            // this project folder. Compare Git names only after projecting to one root.
            var prefix = await GetRepositoryPrefixAsync(workingDirectory, ct);
            var existing = new HashSet<string>(entries.Select(e => e.RelativePath), StringComparer.Ordinal);
            bool AlreadyListed(string path) => prefix is not null &&
                existing.Contains(prefix.Length == 0 ? path : prefix + "/" + path);
            foreach (var rel in untrackedOut.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (AlreadyListed(rel.TrimEnd('/'))) continue;
                if (entries.Count >= reviewFileLimit)
                {
                    omitsUntrackedFilesAtLimit = true;
                    break;
                }
                var full = Path.Combine(workingDirectory, rel);
                if (!_machine.IsRemote && rel.EndsWith('/'))
                {
                    // Git emits an embedded repository as a directory entry. An unborn
                    // repository has no commit to represent in a worktree review.
                    var nestedPath = rel.TrimEnd('/');
                    if (AlreadyListed(nestedPath) || !Directory.Exists(full)) continue;
                    var (code, output, _) = await RunGitAsync(full,
                        ["rev-parse", "--show-toplevel", "--verify", "HEAD^{commit}"], ct);
                    var nested = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (code != 0 || nested.Length != 2 ||
                        !WorktreeManager.PathsMatch(full, nested[0].TrimEnd('\r'))) continue;
                    var head = nested[1].Trim();
                    if (head.Length is not (40 or 64) || !head.All(Uri.IsHexDigit)) continue;
                    entries.Add(new GitFileDiffEntry("A", nestedPath, 1, 0, [new("", "+", "Subproject commit " + head)])
                        { PathIsWorkingDirectoryRelative = true, IsGitLink = true });
                    continue;
                }
                var lines = new List<GitFileDiffLine>();
                var added = 0;
                // A path discovered by ls-files is not evidence of an empty file.
                var unread = true;
                try
                {
                    var ordinary = LocalMediaPreviewSource.CanonicalMediaPath(full);
                    var fi = new FileInfo(ordinary);
                    var isOrdinary = LocalPdfPreviewSource.HasOrdinaryComponents(ordinary);
                    if (isOrdinary && fi.Exists && fi.Length > reviewUntrackedMaxBytes)
                    {
                        omitsOversizedUntracked = true;
                        continue;
                    }
                    if (isOrdinary && fi.Exists && fi.Length <= 256 * 1024)
                    {
                        var text = await File.ReadAllTextAsync(ordinary, ct);
                        unread = false;
                        if (!text.Contains('\0'))
                        {
                            var split = text.ReplaceLineEndings("\n").Split('\n');
                            var count = split.Length > 0 && split[^1].Length == 0 ? split.Length - 1 : split.Length;
                            added = count;
                            for (var i = 0; i < Math.Min(count, 200); i++)
                                lines.Add(new((i + 1).ToString(), "+", split[i]));
                            if (count > 200)
                                lines.Add(new("", " ", $"… 其余 {count - 200} 行已省略"));
                        }
                    }
                }
                catch { }
                entries.Add(new GitFileDiffEntry("A", rel, added, 0, tracked.PatchesDeferred ? [] : lines)
                    { PathIsWorkingDirectoryRelative = true, OmitsDisplayedLines = !tracked.PatchesDeferred && added > 200, LineCountsUnavailable = unread });
            }
            if (prefix is not null && tracked.BaselineObject is { } baseline && !omitsOversizedUntracked && !omitsUntrackedFilesAtLimit)
                wroteRename = await TryCoalesceUnstagedRenamesAsync(workingDirectory, baseline, prefix, entries, tracked.Entries.Count, ct);
        }

        ct.ThrowIfCancellationRequested();
        GitWorkspaceDiffCompletionMode? mode = null;
        IReadOnlyList<GitFileDiffEntry> final = entries.AsReadOnly();
        if (completionDelta && !wroteRename && untrackedCode == 0 && !omitsOversizedUntracked && !omitsUntrackedFilesAtLimit)
        {
            mode = entries.Count == tracked.Entries.Count ? GitWorkspaceDiffCompletionMode.Unchanged : GitWorkspaceDiffCompletionMode.AppendFiles;
            final = Array.AsReadOnly(entries.Skip(tracked.Entries.Count).ToArray());
        }
        return new(final, omitsOversizedUntracked)
        {
            UsesEmptyTree = tracked.UsesEmptyTree,
            BaselineObject = tracked.BaselineObject,
            PatchesDeferred = tracked.PatchesDeferred,
            CapturedPatchCountsCoverPreview = tracked.CapturedPatchCountsCoverPreview &&
                untrackedCode == 0 && untrackedOut.Length == 0 && !wroteRename &&
                !omitsOversizedUntracked && !omitsUntrackedFilesAtLimit,
            OmitsUntrackedFilesAtLimit = omitsUntrackedFilesAtLimit,
            IsIncomplete = untrackedCode != 0,
            CompletionMode = mode
        };
    }

    private static void ParseMultiFileUnifiedDiff(string rawDiff, List<GitFileDiffEntry> entries)
    {
        if (string.IsNullOrEmpty(rawDiff)) return;
        var rawLines = rawDiff.ReplaceLineEndings("\n").Split('\n');
        string? currentPath = null, previousPath = null, oldMode = null, newMode = null;
        var currentStatus = "M";
        var currentLines = new List<GitFileDiffLine>();
        var omitsLines = false;
        var isBinary = false;
        var inHunk = false;
        var added = 0;
        var removed = 0;
        var oldLine = 0;
        var newLine = 0;
        var reviewHunks = new List<GitDiffReviewHunk>();
        var reviewHunksValid = true;
        var reviewHunkStart = 0;
        var reviewOldRemaining = 0;
        var reviewNewRemaining = 0;
        var eofEvidence = new GitDiffEofMarkerEvidence();

        void FinishReviewHunk()
        {
            if (!inHunk || !reviewHunksValid) return;
            if (omitsLines || reviewOldRemaining != 0 || reviewNewRemaining != 0 ||
                currentLines.Count <= reviewHunkStart)
                reviewHunksValid = false;
            else
                reviewHunks.Add(new(reviewHunkStart, currentLines.Count - reviewHunkStart));
        }

        void AppendPreviewLine(int number, string marker, string rawLine)
        {
            if (reviewHunksValid)
            {
                if (marker != "+" && reviewOldRemaining-- <= 0 ||
                    marker != "-" && reviewNewRemaining-- <= 0)
                    reviewHunksValid = false;
            }
            const int trackedPreviewLineLimit = 250;
            eofEvidence.ObserveSource(marker[0], currentLines.Count < trackedPreviewLineLimit ? currentLines.Count : -1);
            if (currentLines.Count < trackedPreviewLineLimit)
                currentLines.Add(new(number.ToString(), marker, rawLine[1..]));
            else
                omitsLines = true;
        }

        void Flush()
        {
            if (currentPath is null) return;
            FinishReviewHunk();
            eofEvidence.FinishFile((index, side) => currentLines[index] = currentLines[index] with
            { MissingNewline = currentLines[index].MissingNewline | side }, complete: !isBinary);
            entries.Add(new GitFileDiffEntry(currentStatus, currentPath, added, removed, currentLines.ToArray())
                {
                    OmitsDisplayedLines = omitsLines,
                    ReviewHunks = reviewHunksValid && !omitsLines && !isBinary
                        ? Array.AsReadOnly(reviewHunks.ToArray()) : Array.Empty<GitDiffReviewHunk>(),
                    IsBinary = isBinary,
                    PreviousPath = currentStatus == "R" ? previousPath : null,
                    IsNowExecutable = (oldMode, newMode) switch
                    {
                        ("100644", "100755") => true,
                        ("100755", "100644") => false,
                        _ => null
                    }
                });
            isBinary = false;
            omitsLines = false;
            inHunk = false;
            currentPath = previousPath = oldMode = newMode = null;
            currentStatus = "M";
            currentLines.Clear();
            eofEvidence = new();
            reviewHunks.Clear();
            reviewHunksValid = true;
            added = 0;
            removed = 0;
        }

        for (var rawIndex = 0; rawIndex < rawLines.Length; rawIndex++)
        {
            var line = rawLines[rawIndex];
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                var paths = line["diff --git ".Length..];
                var bIdx = paths.IndexOf(" b/", StringComparison.Ordinal);
                currentPath = GitPatchPath.TryReadRepeatedPath(paths) ?? (bIdx >= 0 ? paths[(bIdx + 3)..] : paths);
                currentStatus = "M";
                continue;
            }
            if (currentPath is null) continue;
            if (!inHunk && !line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                eofEvidence.ObserveFileHeader(line);
                if (line.StartsWith("new file mode ", StringComparison.Ordinal)) currentStatus = "A";
                else if (line.StartsWith("deleted file mode ", StringComparison.Ordinal)) currentStatus = "D";
                else if (line.StartsWith("old mode ", StringComparison.Ordinal)) oldMode = line["old mode ".Length..];
                else if (line.StartsWith("new mode ", StringComparison.Ordinal)) newMode = line["new mode ".Length..];
                else if (line.StartsWith("rename from ", StringComparison.Ordinal))
                {
                    currentStatus = "R";
                    previousPath = GitPatchPath.ForDisplay(line["rename from ".Length..]);
                }
                else if (currentStatus == "R" && line.StartsWith("rename to ", StringComparison.Ordinal))
                    currentPath = GitPatchPath.ForDisplay(line["rename to ".Length..]);
                else if (line == "GIT binary patch" || (line.StartsWith("Binary files ", StringComparison.Ordinal) &&
                    line.EndsWith(" differ", StringComparison.Ordinal)))
                    isBinary = true;
                continue;
            }

            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                FinishReviewHunk();
                eofEvidence.StartHunk(line);
                reviewHunkStart = currentLines.Count;
                if (!GitDiffReviewHunk.TryReadHeader(line, out reviewOldRemaining, out reviewNewRemaining))
                    reviewHunksValid = false;
                inHunk = true;
                var parts = line.Split(' ');
                if (parts.Length >= 3)
                {
                    oldLine = ParseHunkStart(parts[1]);
                    newLine = ParseHunkStart(parts[2]);
                }
                continue;
            }

            if (line.StartsWith("+", StringComparison.Ordinal))
            {
                added++;
                AppendPreviewLine(newLine, "+", line);
                newLine++;
            }
            else if (line.StartsWith("-", StringComparison.Ordinal))
            {
                removed++;
                AppendPreviewLine(oldLine, "-", line);
                oldLine++;
            }
            else if (line.StartsWith(" ", StringComparison.Ordinal))
            {
                AppendPreviewLine(newLine, " ", line);
                oldLine++;
                newLine++;
            }
            else if (line == GitDiffEofMarkerEvidence.Marker)
                eofEvidence.ObserveMarker();
            else
            {
                eofEvidence.ObserveOther(line.Length == 0 && rawIndex == rawLines.Length - 1);
                if (line.Length != 0) reviewHunksValid = false;
            }
        }
        Flush();
    }

    private static int ParseHunkStart(string token)
    {
        var span = token.AsSpan().TrimStart(['-', '+']);
        var comma = span.IndexOf(',');
        if (comma >= 0) span = span[..comma];
        return int.TryParse(span, out var value) ? value : 1;
    }

    // Registration records are also needed by recovery and cleanup, even when the path is absent.
    public async Task<IReadOnlyList<GitWorktreeEntry>> ListWorktreesAsync(string workingDirectory, CancellationToken ct = default) =>
        (await ReadWorktreeRegistrationsAsync(workingDirectory, ct)).Select(record => record.Entry).ToArray();

    internal async Task<IReadOnlyList<GitWorktreeEntry>> ListCurrentWorktreesAsync(
        string workingDirectory, CancellationToken ct, List<GitWorktreeEntry>? omitted = null)
    {
        if (await GetCommonGitDirectoryAsync(workingDirectory, ct) is not { } common)
            return [];
        var current = new List<GitWorktreeEntry>();
        foreach (var registration in await ReadWorktreeRegistrationsAsync(workingDirectory, ct))
        {
            var path = registration.Entry.Path;
            if (registration.Bare || !_machine.IsAbsolute(path)) continue;
            omitted?.Add(registration.Entry);
            if (registration.Prunable) continue;
            try
            {
                if (!await _machine.DirectoryExistsAsync(path, ct)) continue;
                var (code, output, _) = await RunGitAsync(path,
                    ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir", "--absolute-git-dir"], ct);
                var values = output.TrimEnd('\r', '\n').Split('\n').Select(value => value.TrimEnd('\r')).ToArray();
                if (code != 0 || values.Length != 3 || !values.All(_machine.IsAbsolute) ||
                    !_machine.SamePath(path, values[0]) || !_machine.SamePath(common, values[1]))
                    continue;

                var admin = values[2];
                if (!_machine.SamePath(common, admin))
                {
                    // A copied .git pointer may resolve to the same repository from a different path.
                    // The linked worktree's administrative record must point back to this checkout.
                    var parent = _machine.Parent(admin);
                    if (parent is null || !_machine.SamePath(parent, _machine.Resolve("worktrees", common)))
                        continue;
                    var backlink = (await _machine.ReadTextAsync(_machine.Resolve("gitdir", admin), 16 * 1024, ct))?
                        .TrimEnd('\r', '\n');
                    if (string.IsNullOrEmpty(backlink) || backlink.Contains('\0') ||
                        !_machine.SamePath(_machine.Resolve(backlink, admin), _machine.Resolve(".git", path)))
                        continue;
                }
                current.Add(registration.Entry);
                omitted?.RemoveAt(omitted.Count - 1);
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is (IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException))
            {
                // A path that disappeared or became inaccessible is not a current checkout.
            }
        }
        ct.ThrowIfCancellationRequested();
        return current;
    }

    private sealed record WorktreeRegistration(GitWorktreeEntry Entry, bool Bare, bool Prunable);

    private async Task<IReadOnlyList<WorktreeRegistration>> ReadWorktreeRegistrationsAsync(
        string workingDirectory, CancellationToken ct)
    {
        var environment = new Dictionary<string, string> { ["LC_ALL"] = "C", ["GIT_OPTIONAL_LOCKS"] = "0" };
        var (code, stdout, stderr) = await _machine.RunAsync(workingDirectory, "git",
            ["worktree", "list", "--porcelain", "-z"], ct, environment: environment);
        var legacy = code == 129 && stderr.Split('\n').Any(line =>
            line.TrimEnd('\r') is "error: unknown switch `z'" or "error: unknown option `z'" or
                "error: unknown option `-z'");
        if (legacy)
            (code, stdout, _) = await _machine.RunAsync(workingDirectory, "git",
                ["worktree", "list", "--porcelain"], ct, environment: environment);
        if (code != 0) return [];

        var entries = new List<WorktreeRegistration>();
        string? path = null;
        string? head = null;
        string? branch = null;
        bool bare = false, prunable = false, detached = false, unborn = false, malformed = false;

        void Flush()
        {
            // Older Git does not always quote newlines in a worktree path.
            // Never salvage individual fields from a malformed legacy record.
            if (path is not null && (!legacy || !malformed && _machine.IsAbsolute(path) &&
                !path.Any(char.IsControl) && !path.Contains('\uFFFD') &&
                (bare || (unborn
                    ? !detached && branch is { Length: > 0 } && (head is null ||
                        head is { Length: 40 or 64 } && head.All(c => c == '0'))
                    : head is { Length: 40 or 64 } && head.All(char.IsAsciiHexDigit) &&
                        (branch is not null || detached)))))
                entries.Add(new(new GitWorktreeEntry(path, branch, head), bare, prunable));
            path = head = branch = null;
            bare = prunable = detached = unborn = malformed = false;
        }

        foreach (var field in stdout.Split(legacy ? '\n' : '\0'))
        {
            var trimmed = legacy ? field.TrimEnd('\r') : field;
            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }
            if (trimmed.StartsWith("worktree ", StringComparison.Ordinal))
            {
                if (path is not null) malformed = true;
                path = trimmed["worktree ".Length..];
                if (legacy) path = GitPatchPath.ForDisplay(path);
            }
            else if (trimmed == "bare") bare = true;
            else if (trimmed == "prunable" || trimmed.StartsWith("prunable ", StringComparison.Ordinal)) prunable = true;
            else if (trimmed.StartsWith("HEAD ", StringComparison.Ordinal))
                head = trimmed["HEAD ".Length..];
            else if (trimmed.StartsWith("branch ", StringComparison.Ordinal))
            {
                const string heads = "refs/heads/";
                var reference = trimmed["branch ".Length..];
                branch = reference.StartsWith(heads, StringComparison.Ordinal) ? reference[heads.Length..] : reference;
            }
            else if (trimmed == "detached") detached = true;
            else if (trimmed == "unborn") unborn = true;
            else if (trimmed != "locked" && !trimmed.StartsWith("locked ", StringComparison.Ordinal)) malformed = true;
        }
        Flush();
        return entries;
    }

    public async Task<string> ReadFileContentAsync(string fullPath, int? startLine = null, int? endLine = null, CancellationToken ct = default)
    {
        if (!File.Exists(fullPath))
            return string.Empty;

        var lines = await File.ReadAllLinesAsync(fullPath, ct);
        if (startLine is null && endLine is null)
            return string.Join('\n', lines);

        var s = Math.Max(1, startLine ?? 1) - 1;
        var e = Math.Min(lines.Length, endLine ?? lines.Length);
        return s >= e ? string.Empty : string.Join('\n', lines[s..e]);
    }

    private Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(
        string workingDirectory, IReadOnlyList<string> args, CancellationToken ct) =>
        _machine.RunAsync(workingDirectory, "git", args, ct);
}
