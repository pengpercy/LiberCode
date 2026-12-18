using System.Diagnostics;
using System.Security.Cryptography;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitSelectiveStageResult { Staged, StaleOrUnsupported, IndexBusy, Failed }

/// <summary>A read-only confirmation for one tracked local text file, never a path pattern or a group.</summary>
public sealed class GitSelectiveStageOffer
{
    internal GitSelectiveStageOffer(string checkout, string path, string identity, string indexPath, string indexStamp,
        string fileIdentity, string patch, GitStagePatch? hunks)
    {
        Checkout = checkout;
        RelativePath = path;
        Identity = identity;
        IndexPath = indexPath;
        Patch = patch;
        IndexStamp = indexStamp;
        FileIdentity = fileIdentity;
        Selection = hunks;
    }

    public string Checkout { get; }
    public string RelativePath { get; }
    public string Patch { get; }
    public IReadOnlyList<GitStageHunk> Hunks => Selection?.Hunks ?? [];
    internal GitStagePatch? Selection { get; }
    internal string IndexStamp { get; }
    internal string FileIdentity { get; }
    internal string Identity { get; }
    internal string IndexPath { get; }
}

public sealed class GitSelectiveStage
{
    private const int MaximumFileBytes = 2 * 1024 * 1024;
    private const int MaximumPatchLength = 5 * 1024 * 1024;

    public async Task<GitSelectiveStageOffer?> InspectAsync(string checkout, string relativePath, CancellationToken token = default)
    {
        try
        {
            return await InspectCoreAsync(checkout, relativePath, null, token);
        }
        catch (Exception error) when (IsExpectedIo(error)) { return null; }
    }

    public async Task<bool> IsCurrentAsync(GitSelectiveStageOffer offer, CancellationToken token = default) =>
        Matches(offer, await InspectAsync(offer.Checkout, offer.RelativePath, token));

    public Task<GitSelectiveStageResult> StageAsync(GitSelectiveStageOffer offer, CancellationToken token = default) =>
        StageCoreAsync(offer, offer.Patch, token);

    public Task<GitSelectiveStageResult> StageHunksAsync(GitSelectiveStageOffer offer,
        IReadOnlyCollection<int> selected, CancellationToken token = default) =>
        offer.Selection?.Select(selected) is { } patch ? StageCoreAsync(offer, patch, token)
            : Task.FromResult(GitSelectiveStageResult.StaleOrUnsupported);

    private async Task<GitSelectiveStageResult> StageCoreAsync(GitSelectiveStageOffer offer, string patch, CancellationToken token)
    {
        string? ownedLock = null;
        string? lockIdentity = null;
        string? temporaryDirectory = null;
        try
        {
            // Bind the repository again before creating anything. Git itself uses
            // index.lock to exclude writers; never assume owning a temp index is enough.
            var identity = await IdentityAsync(offer.Checkout, token);
            if (identity != (offer.Identity, offer.IndexPath)) return GitSelectiveStageResult.StaleOrUnsupported;
            if (!IsOrdinaryEntry(offer.IndexPath, directory: false)) return GitSelectiveStageResult.StaleOrUnsupported;
            var lockPath = offer.IndexPath + ".lock";
            FileStream lockFile;
            try
            {
                lockFile = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                ownedLock = lockPath;
            }
            catch (IOException) when (File.Exists(lockPath) || new FileInfo(lockPath).LinkTarget is not null)
            {
                return GitSelectiveStageResult.IndexBusy;
            }

            await using (lockFile)
            {
                lockIdentity = await EntryIdentityAsync(lockPath, RegularFile, CancellationToken.None);
                if (lockIdentity is null) return GitSelectiveStageResult.Failed;
                temporaryDirectory = Directory.CreateTempSubdirectory("libercode-stage-").FullName;
                var indexCopy = Path.Combine(temporaryDirectory, "index");
                File.Copy(offer.IndexPath, indexCopy);
                var current = await InspectCoreAsync(offer.Checkout, offer.RelativePath, indexCopy, token);
                if (!Matches(offer, current)) return GitSelectiveStageResult.StaleOrUnsupported;

                var stage = await GitAsync(offer.Checkout, [
                    "apply", "--cached", "--whitespace=nowarn", "-"
                ], token, indexCopy, patch);
                if (stage.ExitCode != 0) return GitSelectiveStageResult.Failed;

                // Check the real state once more. A worktree change during the
                // operation never changes the bytes being staged, even if it
                // occurs after this last observation: only the captured patch can enter the index.
                var stillCurrent = await InspectCoreAsync(offer.Checkout, offer.RelativePath, null, token);
                if (!Matches(offer, stillCurrent)) return GitSelectiveStageResult.StaleOrUnsupported;
                await using var staged = File.OpenRead(indexCopy);
                await staged.CopyToAsync(lockFile, token);
                await lockFile.FlushAsync(token);
                lockFile.Flush(flushToDisk: true);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(lockPath, File.GetUnixFileMode(offer.IndexPath));
            }

            token.ThrowIfCancellationRequested();
            if (!await StillOwnsLockAsync(lockPath, lockIdentity))
                return GitSelectiveStageResult.StaleOrUnsupported;
            File.Move(lockPath, offer.IndexPath, overwrite: true);
            ownedLock = null;
            return GitSelectiveStageResult.Staged;
        }
        catch (Exception error) when (IsExpectedIo(error)) { return GitSelectiveStageResult.Failed; }
        finally
        {
            if (ownedLock is not null && await StillOwnsLockAsync(ownedLock, lockIdentity))
                try { File.Delete(ownedLock); } catch (Exception error) when (IsExpectedIo(error)) { }
            if (temporaryDirectory is not null)
                try { Directory.Delete(temporaryDirectory, recursive: true); } catch (Exception error) when (IsExpectedIo(error)) { }
        }
    }

    private static async Task<bool> StillOwnsLockAsync(string lockPath, string? identity)
    {
        if (identity is null) return false;
        try
        {
            return IsOrdinaryEntry(lockPath, directory: false) &&
                await EntryIdentityAsync(lockPath, RegularFile, CancellationToken.None) == identity;
        }
        catch (Exception error) when (IsExpectedIo(error)) { return false; }
    }

    /// <summary>Compare two inspected offers; never use this instead of a fresh inspection.</summary>
    public static bool IsSameInspectedDiff(GitSelectiveStageOffer previous, GitSelectiveStageOffer current) =>
        ProjectWorkspace.PathComparer.Equals(previous.Checkout, current.Checkout) &&
        string.Equals(previous.RelativePath, current.RelativePath, StringComparison.Ordinal) &&
        Matches(previous, current);

    private static bool Matches(GitSelectiveStageOffer offer, GitSelectiveStageOffer? current) =>
        current is not null && offer.Identity == current.Identity && offer.IndexPath == current.IndexPath &&
        offer.IndexStamp == current.IndexStamp && offer.FileIdentity == current.FileIdentity && offer.Patch == current.Patch;

    private static async Task<GitSelectiveStageOffer?> InspectCoreAsync(string checkout, string path, string? index,
        CancellationToken token)
    {
        if (!ValidPath(path) || !Path.IsPathFullyQualified(checkout)) return null;
        var identity = await IdentityAsync(checkout, token);
        if (identity is not { } bound || !IsOrdinaryEntry(bound.Index, directory: false)) return null;

        var indexStamp = await HashIndexAsync(index ?? bound.Index, token);
        if (indexStamp is null) return null;

        var entry = checkout;
        var pieces = path.Split('/');
        for (var i = 0; i < pieces.Length; i++)
        {
            entry = Path.Combine(entry, pieces[i]);
            if (!IsOrdinaryEntry(entry, directory: i < pieces.Length - 1)) return null;
        }
        if (await EntryIdentityAsync(entry, RegularFile, token) is not { } fileIdentity ||
            new FileInfo(entry).Length > MaximumFileBytes) return null;

        // Git's diff machinery can invoke a clean/process filter to compare
        // working-tree content. Do not execute repository-configured filters.
        var filters = await GitAsync(checkout, ["config", "--get-regexp", @"^filter\..*\.(clean|process)$"], token);
        if (filters.ExitCode != 1) return null;
        foreach (var option in new[] { "core.splitIndex", "core.fsmonitor", "index.sparse" })
        {
            // Query the effective repository setting before overriding any
            // fsmonitor startup. Only absent or expressly disabled modes are supported.
            var setting = await GitAsync(checkout, ["config", "--get", option], token, noFsmonitor: false);
            if (setting.ExitCode != 1 && (setting.ExitCode != 0 ||
                setting.StdOut.Trim() is not ("false" or "no" or "off" or "0"))) return null;
        }
        var split = await GitAsync(checkout, ["rev-parse", "--shared-index-path"], token, index);
        if (split.ExitCode != 0 || split.StdOut.Length != 0) return null;
        var flags = await GitAsync(checkout, ["ls-files", "-v", "-z", "--", path], token, index);
        if (flags.ExitCode != 0 || flags.StdOut != "H " + path + "\0") return null;

        var records = await GitAsync(checkout, ["ls-files", "--stage", "-z", "--", path], token, index);
        var record = records.StdOut;
        var separator = record.IndexOf('\t');
        if (records.ExitCode != 0 || separator < 0 || record[(separator + 1)..] != path + "\0") return null;
        var fields = record[..separator].Split(' ');
        if (fields.Length != 3 || fields[0] is not ("100644" or "100755") || fields[2] != "0" ||
            fields[1].Length is not (40 or 64) || !fields[1].All(char.IsAsciiHexDigit)) return null;
        var size = await GitAsync(checkout, ["cat-file", "-s", fields[1]], token);
        if (size.ExitCode != 0 || !int.TryParse(size.StdOut, out var bytes) || bytes > MaximumFileBytes) return null;

        string[] diff = ["diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames", "--no-relative"];
        var num = await GitAsync(checkout, [..diff, "--numstat", "-z", "--", path], token, index);
        var numFields = num.StdOut.Split('\t', 3);
        if (num.ExitCode != 0 || numFields.Length != 3 || numFields[2] != path + "\0" ||
            !int.TryParse(numFields[0], out _) || !int.TryParse(numFields[1], out _)) return null;

        var diffResult = await GitAsync(checkout, [..diff, "--full-index", "--src-prefix=a/", "--dst-prefix=b/",
            "--output-indicator-new=+", "--output-indicator-old=-", "--output-indicator-context= ", "--unified=3", "--inter-hunk-context=0", "--", path], token, index);
        var patch = diffResult.StdOut;
        if (diffResult.ExitCode != 0 || patch.Length > MaximumPatchLength || patch.IndexOfAny(['\uFFFD', '\0']) >= 0 ||
            !patch.StartsWith("diff --git ", StringComparison.Ordinal) ||
            patch.IndexOf("\ndiff --git ", StringComparison.Ordinal) >= 0 ||
            !patch.Contains("\n@@ ", StringComparison.Ordinal) ||
            await EntryIdentityAsync(entry, RegularFile, token) != fileIdentity ||
            await HashIndexAsync(index ?? bound.Index, token) != indexStamp ||
            await IdentityAsync(checkout, token) != bound) return null;

        return new(checkout, path, bound.Identity, bound.Index, indexStamp, fileIdentity, patch, GitStagePatch.Parse(patch));
    }

    private static async Task<string?> HashIndexAsync(string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length > 64 * 1024 * 1024) return null;
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
    }

    private static async Task<(string Identity, string Index)?> IdentityAsync(string checkout, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return null;
        if (checkout.IndexOfAny(['\r', '\n', '\0']) >= 0 || !Directory.Exists(checkout) ||
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout)) != checkout) return null;

        var info = await GitAsync(checkout,
            ["rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-path", "index", "HEAD"], token);
        var fields = info.StdOut.TrimEnd('\r', '\n').Split('\n');
        if (info.ExitCode != 0 || fields.Length != 4 || fields[0] != checkout || !Path.IsPathFullyQualified(fields[1]) ||
            fields[2] != Path.Combine(fields[1], "index") || fields[3].Length is not (40 or 64) ||
            !fields[3].All(char.IsAsciiHexDigit)) return null;
        var checkoutIdentity = await EntryIdentityAsync(fields[0], "directory", token);
        var indexIdentity = await EntryIdentityAsync(fields[1], "directory", token);
        var head = await GitAsync(checkout, ["symbolic-ref", "-q", "HEAD"], token);
        if (checkoutIdentity is null || indexIdentity is null || head.ExitCode is not (0 or 1)) return null;
        return await EntryIdentityAsync(fields[2], RegularFile, token) is null ? null :
            (fields[3] + "\n" + head.StdOut + "\n" + checkoutIdentity + "\n" + indexIdentity, fields[2]);
    }

    private const string RegularFile = "regular file";

    private static async Task<string?> EntryIdentityAsync(string path, string expectedType, CancellationToken token)
    {
        var start = new ProcessStartInfo("/usr/bin/stat");
        start.Environment["LC_ALL"] = "C";
        string[] args = OperatingSystem.IsMacOS() ? ["-f", "%d:%i:%HT", path] : ["-c", "%d:%i:%F", "--", path];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var stat = await ProjectMachine.RunProcessAsync(start, null, token);
        var pair = stat.StdOut.TrimEnd('\r', '\n').Split(':');
        if (stat.ExitCode != 0 || pair.Length != 3 || !pair.Take(2).All(part => part.Length > 0 && part.All(char.IsAsciiDigit)))
            return null;
        var type = pair[2].ToLowerInvariant();
        return type == expectedType || expectedType == RegularFile && type == "regular empty file"
            ? pair[0] + ":" + pair[1] : null;
    }

    private static bool IsOrdinaryEntry(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        return !attributes.HasFlag(FileAttributes.ReparsePoint) && !attributes.HasFlag(FileAttributes.Device) &&
            attributes.HasFlag(FileAttributes.Directory) == directory;
    }

    private static bool ValidPath(string path) => path.Length is > 0 and <= 4096 &&
        !path.Any(char.IsControl) && !path.Contains('\\') &&
        path.Split('/').All(piece => piece is not ("" or "." or "..") && !piece.Equals(".git", StringComparison.OrdinalIgnoreCase));

    private static bool IsExpectedIo(Exception error) => error is IOException or UnauthorizedAccessException
        or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException;

    private static Task<(int ExitCode, string StdOut, string StdErr)> GitAsync(string checkout, string[] args,
        CancellationToken token, string? index = null, string? input = null, bool noFsmonitor = true)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = checkout };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        if (index is not null) start.Environment["GIT_INDEX_FILE"] = index;
        start.ArgumentList.Add("--literal-pathspecs");
        if (noFsmonitor)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("core.fsmonitor=false");
        }
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.quotePath=false");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return ProjectMachine.RunProcessAsync(start, input, token);
    }
}
