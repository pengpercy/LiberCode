using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public enum GitRemoteTrackingRefreshStatus { Updated, UnsupportedTarget, SelectionChanged, Unavailable }

// This receipt intentionally carries no URL, credentials, or raw Git output.
public sealed record GitRemoteTrackingRefresh(GitRemoteTrackingRefreshStatus Status, string? CommonGitDirectory = null);

public sealed record GitRemoteTrackingObservation(string InputStamp, string RefsGeneration);

public sealed partial class GitWorkspaceService
{
    private sealed record TrackingRefreshTarget(GitWorktreeOwnership Owner, string Remote, string MergeRef, string Url, string Protocol);

    /// <summary>Explicitly refresh an admitted branch's remote-tracking namespace; never update the checkout itself.</summary>
    public async Task<GitRemoteTrackingRefresh> RefreshRemoteTrackingAsync(string directory,
        Func<bool> stillSelected, CancellationToken token = default)
    {
        if (_machine.IsRemote || !stillSelected()) return new(GitRemoteTrackingRefreshStatus.SelectionChanged);
        var target = await ReadTrackingRefreshTargetAsync(directory, token);
        if (target is null) return new(GitRemoteTrackingRefreshStatus.UnsupportedTarget);
        var admission = await new WorktreeManager(_machine).AdmitMutationAsync(target.Owner.Root, token);
        using var lease = admission.Lease;
        if (!admission.Allowed || !stillSelected()) return new(GitRemoteTrackingRefreshStatus.SelectionChanged);
        var hooks = Directory.CreateTempSubdirectory("libercode-empty-fetch-hooks-");
        try
        {
            if (await ReadTrackingRefreshTargetAsync(directory, token) != target ||
                !await HasOrdinaryRemoteTrackingRefsAsync(target, token) || !stillSelected())
                return new(GitRemoteTrackingRefreshStatus.SelectionChanged);
            var environment = new Dictionary<string, string>
            {
                ["LC_ALL"] = "C", ["GIT_OPTIONAL_LOCKS"] = "0", ["GIT_ALLOW_PROTOCOL"] = target.Protocol,
                ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_NO_REPLACE_OBJECTS"] = "1", ["GIT_TERMINAL_PROMPT"] = "0"
            };
            // Respect the user's existing normal Git HTTPS helper on this explicit
            // action. No credentials are requested, inspected, saved or returned here.
            var command = await _machine.RunAsync(target.Owner.Root, "git",
                ["-c", "core.hooksPath=" + hooks.FullName, "-c", "fetch.prune=false", "-c", "fetch.pruneTags=false",
                    "-c", "fetch.writeCommitGraph=false", "-c", "http.followRedirects=false",
                    "fetch", "--quiet", "--atomic", "--no-write-fetch-head", "--no-tags", "--no-recurse-submodules",
                    "--no-auto-gc", "--no-prune", "--refmap=", "--", target.Url,
                    $"+refs/heads/*:refs/remotes/{target.Remote}/*", "^refs/heads/HEAD"],
                token, environment: environment);
            if (command.ExitCode != 0) return new(GitRemoteTrackingRefreshStatus.Unavailable);
            var owner = await ReadWorktreeOwnershipAsync(directory, token);
            return owner is not null && _machine.SamePath(owner.CommonDirectory, target.Owner.CommonDirectory)
                ? new(GitRemoteTrackingRefreshStatus.Updated, target.Owner.CommonDirectory)
                : new(GitRemoteTrackingRefreshStatus.SelectionChanged);
        }
        finally
        {
            try { hooks.Delete(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An empty temporary directory failing cleanup cannot undo a
                // successful atomic ref transaction or its refresh receipt.
            }
        }
    }

    public async Task<bool> SharesRemoteTrackingStoreAsync(string directory, string commonGitDirectory, CancellationToken token = default) =>
        !_machine.IsRemote && await GetCommonGitDirectoryAsync(directory, token) is { } current &&
        _machine.SamePath(current, commonGitDirectory);

    // Used by local ref consumers and tests to detect a linked checkout's
    // stale cached input without ever refreshing an upstream implicitly.
    public async Task<GitRemoteTrackingObservation?> ReadRemoteTrackingObservationAsync(string directory, string remote,
        CancellationToken token = default)
    {
        if (_machine.IsRemote || !ValidTrackingRemoteName(remote) ||
            await ReadWorktreeOwnershipAsync(directory, token) is not { } owner) return null;
        var refs = await RunReadOnlyComparisonAsync(owner.Root,
            ["for-each-ref", "--sort=refname", "--format=%(refname)%09%(objectname)%09%(symref)", $"refs/remotes/{remote}/"], token);
        var head = await RunReadOnlyComparisonAsync(owner.Root, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        var objectId = head.StdOut.TrimEnd('\r', '\n');
        if (refs.ExitCode != 0 || head.ExitCode != 0 || !IsFullObjectId(objectId) ||
            await ReadWorktreeOwnershipAsync(directory, token) != owner) return null;
        var generation = Hash(refs.StdOut);
        return new(Hash($"{owner.Root}\0{owner.CommonDirectory}\0{owner.Reference}\0{objectId}\0{generation}"), generation);

        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    private async Task<TrackingRefreshTarget?> ReadTrackingRefreshTargetAsync(string directory, CancellationToken token)
    {
        const string heads = "refs/heads/";
        if (await ReadWorktreeOwnershipAsync(directory, token) is not { } owner ||
            !owner.Reference.StartsWith(heads, StringComparison.Ordinal) || owner.Reference.Length <= heads.Length ||
            owner.Reference.Any(char.IsControl)) return null;
        var branch = owner.Reference[heads.Length..];
        if (await Config($"branch.{branch}.remote") is not { } remote || !ValidTrackingRemoteName(remote) ||
            await Config($"branch.{branch}.merge") is not { } merge || !merge.StartsWith(heads, StringComparison.Ordinal) ||
            merge == heads + "HEAD" ||
            (await RunReadOnlyComparisonAsync(owner.Root, ["check-ref-format", merge], token)).ExitCode != 0 ||
            await Config($"remote.{remote}.fetch") != $"+refs/heads/*:refs/remotes/{remote}/*" ||
            await Config($"remote.{remote}.url") is not { } url ||
            ResolveExplicitFetchProtocol(url) is not { } protocol) return null;
        var effective = await RunReadOnlyComparisonAsync(owner.Root, ["remote", "get-url", "--all", remote], token);
        if (effective.ExitCode != 0 || effective.StdOut.TrimEnd('\r', '\n') != url) return null;
        if (protocol == "https")
        {
            var redirects = await RunReadOnlyComparisonAsync(owner.Root,
                ["config", "--get-urlmatch", "http.followRedirects", url], token);
            if (redirects.ExitCode != 1 &&
                (redirects.ExitCode != 0 || redirects.StdOut.TrimEnd('\r', '\n') != "false"))
                return null;
        }
        return new(owner, remote, merge, url, protocol);

        async Task<string?> Config(string key)
        {
            var result = await RunReadOnlyComparisonAsync(owner.Root, ["config", "--null", "--get-all", key], token);
            var data = result.StdOut;
            return result.ExitCode == 0 && data.Length > 1 && data.IndexOf('\0') == data.Length - 1 &&
                !data.AsSpan(0, data.Length - 1).ContainsAny('\r', '\n') ? data[..^1] : null;
        }
    }

    private async Task<bool> HasOrdinaryRemoteTrackingRefsAsync(TrackingRefreshTarget target, CancellationToken token)
    {
        var prefix = $"refs/remotes/{target.Remote}/";
        var refs = await RunReadOnlyComparisonAsync(target.Owner.Root,
            ["for-each-ref", "--format=%(refname)%09%(symref)", prefix], token);
        if (refs.ExitCode != 0) return false;
        foreach (var row in refs.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.TrimEnd('\r').Split('\t');
            if (fields.Length != 2 || !fields[0].StartsWith(prefix, StringComparison.Ordinal) ||
                (fields[1].Length != 0 &&
                 (fields[0] != prefix + "HEAD" || !fields[1].StartsWith(prefix, StringComparison.Ordinal))))
                return false;
        }
        return true;
    }

    private static bool ValidTrackingRemoteName(string name) => name.Length is > 0 and <= 80 &&
        char.IsAsciiLetterOrDigit(name[0]) && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static bool OrdinaryLocalGitDirectory(string raw)
    {
        try
        {
            var directory = Path.GetFullPath(raw);
            if (!LocalPdfPreviewSource.IsLocalMount(directory) ||
                !Path.TrimEndingDirectorySeparator(directory).Equals(Path.TrimEndingDirectorySeparator(raw), StringComparison.Ordinal))
                return false;
            for (DirectoryInfo? current = new DirectoryInfo(directory); current is not null; current = current.Parent)
            {
                var attrs = current.Attributes;
                if ((attrs & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 ||
                    (attrs & FileAttributes.Directory) == 0 || !current.Exists) return false;
            }
            return true;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return false; }
    }

    internal static string? ResolveExplicitFetchProtocol(string url)
    {
        if (url.Any(char.IsControl) || url.Length > 4096 || url.Length == 0) return null;
        if (Path.IsPathFullyQualified(url) && !url.StartsWith("//", StringComparison.Ordinal) &&
            !url.StartsWith(@"\\", StringComparison.Ordinal) &&
            OrdinaryLocalGitDirectory(url)) return "file";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (url.StartsWith("file:///", StringComparison.Ordinal) && uri.IsFile && !uri.IsUnc &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
            ResolveExplicitFetchProtocol(uri.LocalPath) == "file") return "file";
        return url.StartsWith("https://", StringComparison.Ordinal) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Length > 0 && uri.AbsolutePath.Length > 1 && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.Query.Length == 0 && uri.Fragment.Length == 0 && !url.Any(char.IsWhiteSpace) && !url.Contains('\\')
            ? "https" : null;
    }
}
