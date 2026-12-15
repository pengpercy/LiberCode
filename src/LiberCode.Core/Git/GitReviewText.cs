using System.Globalization;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public sealed record GitDiffFileVersions(string OldContents, string NewContents);
public enum GitDiffVersionSides { Both, Added, Deleted }

public sealed partial class GitWorkspaceService
{
    private static readonly UTF8Encoding StrictPatchUtf8 = new(false, true);

    private async Task<(int ExitCode, string StdOut, string StdErr)> ReadPatchOutputAsync(string directory, string[] args,
        IReadOnlyDictionary<string, string> environment, CancellationToken token)
    {
        var result = await _machine.RunLosslessLocalOutputAsync(directory, "git", args, token, environment);
        return _machine.SupportsLosslessLocalOutput && result.ExitCode == 0
            ? (result.ExitCode, DecodePatch(result.StdOut, token), result.StdErr) : result;
    }

    // Latin-1 is the byte carrier, not the source encoding. Decode Git
    // headers as UTF-8; detect legacy source text separately for each side
    // of each file. In particular, no Unicode character becomes a frame.
    private static string DecodePatch(string wire, CancellationToken token)
    {
        try { return StrictPatchUtf8.GetString(Encoding.Latin1.GetBytes(wire)); }
        catch (DecoderFallbackException) { }

        var original = wire.Split('\n');
        var decoded = original.Select(line => Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(line))).ToArray();
        var oldSide = new List<int>();
        var newSide = new List<int>();
        var inHunk = false;
        for (var i = 0; i < original.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var line = original[i];
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                DecodeSide(oldSide);
                DecodeSide(newSide);
                oldSide.Clear();
                newSide.Clear();
                inHunk = false;
            }
            else if (line.StartsWith("@@ ", StringComparison.Ordinal)) inHunk = true;
            else if (inHunk && line.Length > 0)
            {
                if (line[0] is '-' or ' ') oldSide.Add(i);
                if (line[0] is '+' or ' ') newSide.Add(i);
            }
        }
        DecodeSide(oldSide);
        DecodeSide(newSide);
        return string.Join('\n', decoded);

        void DecodeSide(List<int> records)
        {
            if (records.Count == 0) return;
            var size = records.Sum(index => (long)original[index].Length);
            if (size > PreviewTextDecoder.MaximumBytes) return;
            var body = string.Join('\n', records.Select(index => original[index][1..]));
            var bytes = Encoding.Latin1.GetBytes(body);
            string text;
            try { text = StrictPatchUtf8.GetString(bytes); }
            catch (DecoderFallbackException)
            {
                try { text = PreviewTextDecoder.Decode(bytes).Text; }
                catch (InvalidDataException) { return; }
            }
            var lines = text.Split('\n');
            if (lines.Length != records.Count) return;
            for (var i = 0; i < lines.Length; i++)
                decoded[records[i]] = original[records[i]][0] + lines[i];
        }
    }

    /// <summary>Reads the present sides of the pinned diff without opening the absent side or writing the index.</summary>
    public async Task<GitDiffFileVersions?> ReadWorkspaceDiffFileVersionsAsync(string directory, string checkoutRoot,
        string baselineObject, string relativePath, CancellationToken token = default,
        GitDiffVersionSides sides = GitDiffVersionSides.Both, string? previousPath = null)
    {
        if (!_machine.SupportsLosslessLocalOutput || !IsFullObjectId(baselineObject) ||
            sides is not (GitDiffVersionSides.Both or GitDiffVersionSides.Added or GitDiffVersionSides.Deleted) ||
            !IsReviewGitPath(relativePath) ||
            previousPath is not null && (sides != GitDiffVersionSides.Both ||
                string.Equals(previousPath, relativePath, StringComparison.Ordinal) || !IsReviewGitPath(previousPath) ||
                WorkspaceFilePreviewRoute.Resolve(previousPath, checkoutRoot, [directory]).Kind != WorkspaceFilePreviewKind.File) ||
            await GetRepositoryRootAsync(directory, token) is not { } actualRoot ||
            !_machine.SamePath(checkoutRoot, actualRoot) ||
            WorkspaceFilePreviewRoute.Resolve(relativePath, checkoutRoot, [directory]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } destination })
            return null;

        if (sides != GitDiffVersionSides.Deleted &&
            await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(destination, directory, [directory], token) is null)
            return null;

        try
        {
            var oldText = "";
            if (sides != GitDiffVersionSides.Added)
            {
                // A rename's previous name belongs to the pinned tree, never the current disk.
                var old = await ReadReviewBaseBlobAsync(checkoutRoot, baselineObject, previousPath ?? relativePath, token);
                if (old is null) return null;
                oldText = PreviewTextDecoder.Decode(old).Text;
            }
            if (sides == GitDiffVersionSides.Deleted) return new(oldText, "");

            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(destination, directory, [directory], token) is null)
                return null;
            using var input = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous);
            if (input.Length > PreviewTextDecoder.MaximumBytes) return null;
            var next = new byte[(int)input.Length];
            await input.ReadExactlyAsync(next, token);
            if (input.ReadByte() != -1) return null;
            return new(oldText, PreviewTextDecoder.Decode(next).Text);
        }
        catch (InvalidDataException) { return null; }
    }

    private static bool IsReviewGitPath(string path) => !string.IsNullOrEmpty(path) && !Path.IsPathRooted(path) &&
        !path.Split('/').Any(part => part is "" or "." or ".." || part.Contains('\\') || part.Any(char.IsControl));

    private async Task<byte[]?> ReadReviewBaseBlobAsync(string checkoutRoot, string baselineObject,
        string relativePath, CancellationToken token, int maximumBytes = PreviewTextDecoder.MaximumBytes, string? expectedMode = null)
    {
        var safe = new Dictionary<string, string>
        {
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = "",
            ["GIT_NO_REPLACE_OBJECTS"] = "1"
        };
        var tree = await _machine.RunAsync(checkoutRoot, "git",
            ["--literal-pathspecs", "ls-tree", "-z", "--full-tree", baselineObject, "--", relativePath],
            token, environment: safe);
        if (tree.ExitCode != 0 || tree.StdOut.Split('\0') is not [var row, ""]) return null;
        var tab = row.IndexOf('\t');
        if (tab < 0 || !string.Equals(row[(tab + 1)..], relativePath, StringComparison.Ordinal) ||
            row[..tab].Split(' ') is not [var mode, "blob", var blob] ||
            mode is not ("100644" or "100755") ||
            expectedMode is not null && mode != expectedMode || !IsFullObjectId(blob))
            return null;
        var length = await _machine.RunAsync(checkoutRoot, "git", ["cat-file", "-s", blob], token, environment: safe);
        if (length.ExitCode != 0 || !int.TryParse(length.StdOut.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            size < 0 || size > maximumBytes) return null;
        var old = await _machine.RunLosslessLocalOutputAsync(checkoutRoot, "git", ["cat-file", "blob", blob], token, safe, maximumBytes);
        return old.ExitCode == 0 && old.StdOut.Length == size ? Encoding.Latin1.GetBytes(old.StdOut) : null;
    }

    private static bool IsFullObjectId(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);
}
