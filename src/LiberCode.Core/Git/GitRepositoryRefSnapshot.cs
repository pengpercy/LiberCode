using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Git;

public sealed record GitRefSnapshot(string? HeadRef, string HeadObjectId,
    string RefsGeneration, string InputStamp, int RefBytes);
public sealed record GitRefStatusPoll(GitRefSnapshot Snapshot, GitTrackingBranchStatus? Tracking, GitDefaultBranchDelta? DefaultDelta)
{
    public string InputStamp => Snapshot.InputStamp;
}

public sealed partial class GitWorkspaceService
{
    private static readonly IReadOnlyDictionary<string, string> RefSnapshotEnvironment = new Dictionary<string, string>
    {
        ["LC_ALL"] = "C", ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_OPTIONAL_LOCKS"] = "0",
        ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_NO_REPLACE_OBJECTS"] = "1", ["GIT_TERMINAL_PROMPT"] = "0"
    };

    public async Task<GitRefSnapshot?> ReadRefSnapshotAsync(string directory, CancellationToken token = default)
    {
        if (_machine.IsRemote || !_machine.IsAbsolute(directory) || !Directory.Exists(directory)) return null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        var ct = budget.Token;
        try
        {
            var first = await Capture();
            // This detects ordinary drift without locking or changing the
            // repository. It is not an atomic snapshot across Git processes.
            return first is not null && first == await Capture() ? first : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException) { return null; }

        async Task<(int ExitCode, string Text)> Git(int cap, params string[] args)
        {
            var result = await _machine.RunLosslessLocalOutputAsync(directory, "git", args, ct,
                environment: RefSnapshotEnvironment, maximumOutputBytes: cap);
            if (result.StdOut.Length > cap) throw new InvalidDataException("Git snapshot output exceeds its limit.");
            return (result.ExitCode, result.StdOut);
        }

        byte[] Raw(string wire) => _machine.SupportsLosslessLocalOutput ? Encoding.Latin1.GetBytes(wire) : Encoding.UTF8.GetBytes(wire);
        string Decode(string wire) => _machine.SupportsLosslessLocalOutput ? new UTF8Encoding(false, true).GetString(Raw(wire)) : wire;

        async Task<GitRefSnapshot?> Capture()
        {
            var location = await Git(64 * 1024, "rev-parse", "--path-format=absolute", "--show-toplevel", "--git-dir", "--git-common-dir");
            if (location.ExitCode != 0) return null;
            var paths = Decode(location.Text).TrimEnd('\r', '\n').Split('\n').Select(p => p.TrimEnd('\r')).ToArray();
            if (paths.Length != 3 || paths.Any(p => p.Any(char.IsControl) || !_machine.IsAbsolute(p))) return null;
            var symbolic = await Git(64 * 1024, "symbolic-ref", "--quiet", "HEAD");
            string? name = symbolic.ExitCode == 0 ? Decode(symbolic.Text).TrimEnd('\r', '\n') : null;
            const string heads = "refs/heads/";
            if (symbolic.ExitCode is not (0 or 1) ||
                (name is not null && (!name.StartsWith(heads, StringComparison.Ordinal) || name.Length == heads.Length ||
                    name.Any(char.IsControl))) || (name is null && symbolic.Text.Length != 0)) return null;

            var revision = await Git(1024, "rev-parse", "--verify", "HEAD");
            var head = revision.Text.TrimEnd('\r', '\n');
            if (revision.ExitCode != 0 || !IsFullObjectId(head)) return null;

            var refs = await Git(8 * 1024 * 1024, "show-ref", "--head");
            if (refs.ExitCode != 0 || !refs.Text.EndsWith('\n')) return null;
            var wireName = name is not null && _machine.SupportsLosslessLocalOutput
                ? Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(name)) : name;
            var sawAttached = wireName is null;
            var cursor = 0;
            var count = 0;
            while (cursor < refs.Text.Length)
            {
                var lineEnd = refs.Text.IndexOf('\n', cursor);
                if (lineEnd < 0 || !ValidRefLine(refs.Text.AsSpan(cursor, lineEnd - cursor).TrimEnd('\r'), count == 0,
                    head, wireName, ref sawAttached)) return null;
                count++;
                cursor = lineEnd + 1;
            }
            if (count == 0 || !sawAttached) return null;

            var worktrees = await Git(1024 * 1024, "worktree", "list", "--porcelain", "-z");
            if (worktrees.ExitCode != 0 || !worktrees.Text.EndsWith("\0\0", StringComparison.Ordinal)) return null;
            var shallow = await Git(1024, "rev-parse", "--is-shallow-repository");
            if (shallow.ExitCode != 0) return null;
            var shallowState = shallow.Text.TrimEnd('\r', '\n');
            if (shallowState is not ("true" or "false")) return null;
            var ancestry = await HashRefSnapshotShallowAsync(paths[2], shallowState == "true", ct);
            if (ancestry is null) return null;

            var bytes = Raw(refs.Text);
            var generation = HashFields(Digest(bytes), Digest(Raw(worktrees.Text)), ancestry);
            return new(name, head, generation, HashFields(paths[0], paths[1], paths[2], name ?? "", head, generation), bytes.Length);
        }

        static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        static string HashFields(params string[] fields) => Digest(Encoding.UTF8.GetBytes(string.Join('\0', fields)));
        static bool ValidRefLine(ReadOnlySpan<char> line, bool first, string head, string? attached, ref bool sawAttached)
        {
            if (line.Length < head.Length + 2 || line[head.Length] != ' ') return false;
            var oid = line[..head.Length];
            var reference = line[(head.Length + 1)..];
            if (first) return oid.SequenceEqual(head) && reference.SequenceEqual("HEAD");
            foreach (var character in oid) if (!char.IsAsciiHexDigit(character)) return false;
            if (!reference.StartsWith("refs/", StringComparison.Ordinal) || reference.Contains('\0')) return false;
            if (attached is not null && reference.SequenceEqual(attached))
            {
                if (!oid.SequenceEqual(head)) return false;
                sawAttached = true;
            }
            return true;
        }
    }

    private static async Task<string?> HashRefSnapshotShallowAsync(string commonDirectory, bool expectedShallow,
        CancellationToken token)
    {
        var path = Path.Combine(commonDirectory, "shallow");
        const int max = 1024 * 1024;
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return expectedShallow ? null : "complete"; }
        if (!expectedShallow || (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0 ||
            !await GitCommitPreparation.IsRegularFileAsync(path, token)) return null;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is <= 0 or > max) return null;
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, token);
        if (input.ReadByte() != -1 || bytes[^1] != (byte)'\n') return null;
        var lines = Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines.Take(lines.Length - 1).Any(line => !IsFullObjectId(line.TrimEnd('\r')))) return null;
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public async Task<GitRefStatusPoll?> ReadRefStatusPollAsync(string directory, CancellationToken token = default)
    {
        var first = await ReadRefSnapshotAsync(directory, token);
        if (first is null) return null;
        const string heads = "refs/heads/";
        // Detached checkout has an exact commit, not an upstream branch.
        if (first.HeadRef is not { } name) return new(first, null, null);
        var branch = name[heads.Length..];
        var tracking = await GetTrackingBranchStatusAsync(directory, branch, token);
        var delta = tracking is null ? await GetNoUpstreamDefaultDeltaAsync(directory, branch, token) : null;
        return first == await ReadRefSnapshotAsync(directory, token) ? new(first, tracking, delta) : null;
    }
}
