using System.ComponentModel;
using System.Diagnostics;

namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    // Once a single local checkout is ready, preserve its comparison target in Git so a later
    // independent opener does not need the original app's managed-worktree record.
    internal async Task RememberRemoteOnlyWorktreeBaseAsync(string source, string checkout,
        string branch, string requested, string commit, CancellationToken token,
        Func<string, FileAttributes>? readLockAttributes = null)
    {
        if (_machine.IsRemote || requested.Length is 0 or > 512 || requested.Any(char.IsControl) ||
            IsFullObjectId(requested)) return;
        const string heads = "refs/heads/", remotes = "refs/remotes/";
        var published = false;
        try
        {
            var refs = await ReadComparisonRefsAsync(source, token);
            if (refs.PrimaryRemote is not { Length: > 0 } primary) return;
            var prefix = remotes + primary + "/";
            var remotePrefix = primary + "/";
            var leaf = requested.StartsWith(prefix, StringComparison.Ordinal) ? requested[prefix.Length..]
                : requested.StartsWith(remotePrefix, StringComparison.Ordinal) ? requested[remotePrefix.Length..] : requested;
            if (leaf.Length == 0 || leaf == "HEAD" || leaf.StartsWith("refs/", StringComparison.Ordinal) ||
                refs.Choices.Any(choice => choice.FullName == heads + leaf || choice.FullName == heads + requested) ||
                !refs.Choices.Any(choice => choice.FullName == prefix + leaf) ||
                // A bare name must not describe two different remote branches.
                requested == leaf && refs.Choices.Count(choice => choice.FullName is { } full && full.StartsWith(remotes, StringComparison.Ordinal) &&
                    full.EndsWith("/" + leaf, StringComparison.Ordinal)) != 1)
                return;
            var exact = prefix + leaf;
            if (requested == leaf)
            {
                var direct = await RunReadOnlyComparisonAsync(source,
                    ["rev-parse", "--verify", "--quiet", "--end-of-options", requested + "^{commit}"], token);
                if (direct.ExitCode != 1) return;
            }
            foreach (var tag in new[] { leaf, requested }.Distinct(StringComparer.Ordinal))
            {
                var tagCheck = await RunReadOnlyComparisonAsync(source, ["show-ref", "--verify", "--quiet", "refs/tags/" + tag], token);
                if (tagCheck.ExitCode != 1) return;
            }

            if (await GetCommonGitDirectoryAsync(source, token) is not { } common ||
                !await OwnsChosenBaseAsync(common, exact)) return;
            var config = Path.Combine(common, "config");
            var lockPath = config + ".lock";
            var stagingDirectory = Path.Combine(common, "libercode-worktree-config-" + Guid.NewGuid().ToString("N"));
            var scratch = Path.Combine(stagingDirectory, "config");
            // Cooperate with ordinary Git writers. Never delete someone else's config.lock.
            var guard = await TryAcquireComparisonConfigLockAsync(lockPath, token, readLockAttributes);
            if (guard is null) return;
            try
            {
                if (await ReadConfigSnapshotAsync(config) is not { } originalConfig) return;
                var key = $"branch.{branch}.";
                if (!await ComparisonSettingsAreAbsentAsync(key)) return;
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stagingDirectory);
                else Directory.CreateDirectory(stagingDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await File.WriteAllBytesAsync(scratch, originalConfig, token);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                if ((await RunReadOnlyComparisonAsync(checkout, ["config", "--file", scratch, key + "t3-merge-base", leaf], token)).ExitCode != 0 ||
                    (await RunReadOnlyComparisonAsync(checkout, ["config", "--file", scratch, key + "t3-merge-base-ref", exact], token)).ExitCode != 0)
                    return;
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(scratch, File.GetUnixFileMode(config));
                if (!await OwnsChosenBaseAsync(common, exact) || !await ComparisonSettingsAreAbsentAsync(key) ||
                    await ReadConfigSnapshotAsync(config) is not { } currentConfig ||
                    !originalConfig.AsSpan().SequenceEqual(currentConfig)) return;
                token.ThrowIfCancellationRequested();
                File.Move(scratch, config, overwrite: true);
                published = true;
            }
            finally
            {
                try { guard.Dispose(); }
                catch (IOException) { }
                DeleteOwned(scratch + ".lock");
                DeleteOwned(scratch);
                try { Directory.Delete(stagingDirectory); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                DeleteOwned(lockPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            if (!published) token.ThrowIfCancellationRequested();
            // The checkout is usable without optional metadata. A busy/foreign lock or inaccessible
            // config never justifies replacing settings or removing an already created checkout.
        }

        async Task<byte[]?> ReadConfigSnapshotAsync(string path)
        {
            const int maximumBytes = 1_048_576;
            var info = new FileInfo(path);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 ||
                info.Length is <= 0 or > maximumBytes) return null;
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 16_384, useAsync: true);
            var length = stream.Length;
            if (length is <= 0 or > maximumBytes) return null;
            var bytes = new byte[(int)length];
            if (await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token) != bytes.Length || stream.ReadByte() != -1)
                return null;
            return bytes;
        }

        async Task<bool> ComparisonSettingsAreAbsentAsync(string key)
        {
            foreach (var setting in new[] { "t3-merge-base-ref", "t3-merge-base", "gh-merge-base" })
            {
                var existing = await RunReadOnlyComparisonAsync(checkout, ["config", "--get", key + setting], token);
                if (existing.ExitCode != 1) return false;
            }
            return true;
        }

        async Task<bool> OwnsChosenBaseAsync(string expectedCommon, string exact)
        {
            if (await ReadWorktreeOwnershipAsync(checkout, token) is not { } owner ||
                !_machine.SamePath(owner.CommonDirectory, expectedCommon) || !_machine.SamePath(owner.Root, checkout) ||
                owner.Reference != heads + branch)
                return false;
            var original = await RunReadOnlyComparisonAsync(source, ["rev-parse", "--verify", exact + "^{commit}"], token);
            var current = await RunReadOnlyComparisonAsync(checkout, ["rev-parse", "--verify", "HEAD^{commit}"], token);
            return original.ExitCode == 0 && original.StdOut.TrimEnd('\r', '\n') == commit &&
                current.ExitCode == 0 && current.StdOut.TrimEnd('\r', '\n') == commit;
        }

        static void DeleteOwned(string path)
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // CreateNew reports the raw EEXIST errno on Unix and a Win32 HRESULT
    // on Windows. A failed parent lookup is not evidence of a competing writer,
    // even if the directory reappears before we can inspect the path.
    private static bool ComparisonLockExists(IOException error) => OperatingSystem.IsWindows()
        ? unchecked((uint)error.HResult) is 0x80070050 or 0x800700B7 // FILE_EXISTS / ALREADY_EXISTS
        : (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && error.HResult == 17; // EEXIST

    internal static async Task<FileStream?> TryAcquireComparisonConfigLockAsync(string path, CancellationToken token,
        Func<string, FileAttributes>? readLockAttributes = null)
    {
        // Never take over an existing entry. Allow one immediate retry when a
        // normal Git writer finished between exclusive creation and inspection.
        var started = Stopwatch.GetTimestamp();
        var budget = TimeSpan.FromMilliseconds(600);
        var retriedDisappearedLock = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException error) when (ComparisonLockExists(error))
            {
                FileAttributes attributes;
                try { attributes = (readLockAttributes ?? File.GetAttributes)(path); }
                catch (FileNotFoundException) when (!retriedDisappearedLock)
                {
                    retriedDisappearedLock = true;
                    continue;
                }
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    throw;

                var remaining = budget - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                {
                    token.ThrowIfCancellationRequested();
                    return null;
                }
                var interval = TimeSpan.FromMilliseconds(40);
                // Observe the lock once more after the final scheduled delay;
                // whether it elapsed late does not require an extra wait.
                await Task.Delay(remaining < interval ? remaining : interval, token).ConfigureAwait(false);
            }
        }
    }
}
