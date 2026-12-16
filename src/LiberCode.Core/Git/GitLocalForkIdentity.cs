using System.Text;

namespace LiberCode.Core.Git;

// Presentation only. Neither identity nor the safe display address is a transport input.
public sealed record GitDisplayRepositoryIdentity(string CanonicalKey, string DisplayName, string DisplayRemote);
public sealed record GitLocalForkIdentity(GitDisplayRepositoryIdentity Primary, GitDisplayRepositoryIdentity? Origin);

public sealed partial class GitWorkspaceService
{
    public async Task<GitLocalForkIdentity?> ReadLocalForkIdentityAsync(string directory, CancellationToken ct = default)
    {
        if (!_machine.SupportsLosslessLocalOutput || !_machine.IsAbsolute(directory) || !await _machine.DirectoryExistsAsync(directory, ct)) return null;
        try
        {
            var result = await _machine.RunLosslessLocalOutputAsync(directory, "git",
                ["config", "--local", "--no-includes", "--null", "--get-regexp", @"^remote\.(origin|upstream)\.url$"], ct,
                environment: CommitReviewEnvironment, maximumOutputBytes: 16 * 1024);
            if (result.ExitCode != 0) return null;

            var framed = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(result.StdOut));
            if (!framed.EndsWith('\0')) return null;
            var records = framed[..^1].Split('\0');
            if (records.Length is < 1 or > 2) return null;
            var foundOrigin = false;
            var foundUpstream = false;
            GitDisplayRepositoryIdentity? origin = null, upstream = null;
            foreach (var row in records)
            {
                var separator = row.IndexOf('\n');
                if (separator <= 0 || separator >= row.Length - 1) return null;
                var name = row[..separator];
                switch (name)
                {
                    case "remote.origin.url" when !foundOrigin:
                        foundOrigin = true;
                        origin = GitRepositoryKey.ForLocalRepositoryDisplay(row[(separator + 1)..]);
                        break;
                    case "remote.upstream.url" when !foundUpstream:
                        foundUpstream = true;
                        upstream = GitRepositoryKey.ForLocalRepositoryDisplay(row[(separator + 1)..]);
                        break;
                    default:
                        return null;
                }
            }

            return upstream is not null
                ? new(upstream, origin is not null && origin.CanonicalKey != upstream.CanonicalKey ? origin : null)
                : origin is not null ? new(origin, null) : null;
        }
        catch (Exception error) when (error is InvalidDataException or DecoderFallbackException or IOException or
                                     UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return null; }
    }
}
