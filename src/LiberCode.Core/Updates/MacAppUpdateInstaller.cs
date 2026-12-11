using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Updates;

/// <summary>Explicit macOS handoff. Never downloads, elevates privileges or removes quarantine.</summary>
public static class MacAppUpdateInstaller
{
    public const string BundleIdentifier = "dev.libercode.app";
    private const string BundleExecutable = "LiberCode";
    private const string TransactionPrefix = ".libercode-update-";
    public const string StartupArgument = "--libercode-update-startup";
    private const string PendingMarker = "pending-startup";
    private const string StartingMarker = "startup-initializing";
    private const string ReadyMarker = "startup-ready";
    internal const int StartupTimeoutSeconds = 90;
    // Use Bash explicitly for its job table (kill %1 does not rely on reusing a
    // numerical PID once the waiter has already exited).
    internal const string SwapShell = "/bin/bash";

    /// <summary>Record startup before any database migration. Never downgrade after this point.</summary>
    public static bool TryBeginStartup(string[] arguments, Version runningVersion) =>
        OperatingSystem.IsMacOS() && WriteStartupMarker(arguments, runningVersion, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ready: false);

    /// <summary>Acknowledge only the exact launched installation, after desktop readiness.</summary>
    public static bool TryAcknowledgeStartup(string[] arguments, Version runningVersion) =>
        OperatingSystem.IsMacOS() && WriteStartupMarker(arguments, runningVersion, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ready: true);

    internal static bool WriteStartupMarker(string[] arguments, Version runningVersion,
        string? executable, string userHome, bool ready)
    {
        if (OperatingSystem.IsWindows() || arguments is not [StartupArgument, var transaction, var token] ||
            !transaction.StartsWith(TransactionPrefix, StringComparison.Ordinal) ||
            !IsTransactionHex(transaction.AsSpan(TransactionPrefix.Length)) || !IsTransactionHex(token) ||
            FindInstalledTarget(executable, userHome) is not { } target) return false;

        // Command line input cannot select a different bundle or an arbitrary file/directory.
        var directory = Path.Combine(Path.GetDirectoryName(target)!, transaction);
        var pending = Path.Combine(directory, PendingMarker);
        var starting = Path.Combine(directory, StartingMarker);
        var destination = ready ? Path.Combine(directory, ReadyMarker) : starting;
        string? temp = null;
        try
        {
            const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            if (!Directory.Exists(directory) || !IsPlainEntry(directory) ||
                File.GetUnixFileMode(directory) != privateMode) return false;
            var expected = Encoding.UTF8.GetBytes($"{token}\n{runningVersion}\n{target}\n");
            if (!MatchesMarker(pending, expected) || (ready && !MatchesMarker(starting, expected))) return false;

            temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".ready-tmp");
            using (var marker = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                marker.Write(expected);
            File.Move(temp, destination);
            temp = null;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
    }

    private static bool MatchesMarker(string path, byte[] expected)
    {
        if (!IsPlainEntry(path) || new FileInfo(path).Length != expected.Length) return false;
        using var marker = File.OpenRead(path);
        if (marker.Length != expected.Length) return false;
        var actual = new byte[expected.Length];
        marker.ReadExactly(actual);
        return CryptographicOperations.FixedTimeEquals(expected, actual) && marker.ReadByte() == -1;
    }

    private static bool IsTransactionHex(ReadOnlySpan<char> value)
    {
        if (value.Length != 32) return false;
        foreach (var c in value)
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }

    public static string? FindInstalledTarget(string? executable, string userHome)
    {
        if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable)) return null;
        var macos = Path.GetDirectoryName(executable);
        var contents = Path.GetDirectoryName(macos);
        var app = Path.GetDirectoryName(contents);
        if (app is null || Path.GetFileName(executable) != BundleExecutable ||
            Path.GetFileName(macos) != "MacOS" || Path.GetFileName(contents) != "Contents" ||
            !Path.GetFileName(app).EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return null;
        var parent = Path.GetDirectoryName(app);
        if (parent != "/Applications" && (string.IsNullOrEmpty(userHome) ||
            parent != Path.Combine(userHome, "Applications"))) return null;
        return new[] { parent, app, contents, macos, executable }.All(IsPlainEntry) ? app : null;
    }

    private static bool IsPlainEntry(string? path)
    {
        if (path is null) return false;
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool TryGetOfficialMacDmg(AvailableUpdate update, Architecture architecture, out byte[] digest)
    {
        digest = [];
        var platform = architecture switch { Architecture.Arm64 => "osx-arm64", Architecture.X64 => "osx-x64", _ => null };
        return platform is not null && UpdateService.AllowsOfficialAsset(update) && update.MatchedAsset is { } asset &&
            asset.Name == $"LiberCode_{update.Version}.{platform}.dmg" && UpdateService.TryReadSha256(asset.Digest, out digest);
    }

    public static async Task<PreparedMacAppUpdate> PrepareAsync(string target, string package,
        Version installedVersion, AvailableUpdate update, CancellationToken ct)
    {
        var architecture = RuntimeInformation.ProcessArchitecture;
        var expectedVersion = update.Version;
        if (!OperatingSystem.IsMacOS() || target != FindInstalledTarget(Environment.ProcessPath,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
            expectedVersion <= installedVersion || !TryGetOfficialMacDmg(update, architecture, out var digest) ||
            update.MatchedAsset is not { } asset || !IsPlainEntry(package))
            throw new IOException("The installed bundle cannot be updated in place.");
        var expectedSize = asset.Size;

        var directory = Path.Combine(Path.GetDirectoryName(target)!, TransactionPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var mount = Path.Combine(directory, "mount");
        var copiedPackage = Path.Combine(directory, "verified.dmg");
        var staged = Path.Combine(directory, "new.app");
        var mountAttempted = false;
        var prepared = false;
        try
        {
            var installedSignature = await ReadBundleSignatureAsync(target, "installed", ct).ConfigureAwait(false);
            var installedRequirement = CreateBundleRequirement(installedSignature);
            await VerifyBundleAsync(target, installedVersion, installedRequirement, "installed", ct).ConfigureAwait(false);

            await using (var source = File.OpenRead(package))
            await using (var destination = new FileStream(copiedPackage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                if (source.Length != expectedSize) throw new IOException("The cached package size has changed.");
                await source.CopyToAsync(destination, ct).ConfigureAwait(false);
                destination.Position = 0;
                if (destination.Length != expectedSize || !CryptographicOperations.FixedTimeEquals(
                        await SHA256.HashDataAsync(destination, ct).ConfigureAwait(false), digest))
                    throw new IOException("The cached package failed verification.");
            }

            Directory.CreateDirectory(mount);
            mountAttempted = true;
            await RunAsync("/usr/bin/hdiutil", "mount-dmg", ct, "attach", "-readonly", "-nobrowse", "-noautoopen",
                "-mountpoint", mount, copiedPackage).ConfigureAwait(false);
            var contained = Path.Combine(mount, "LiberCode.app");
            if (!IsPlainEntry(contained)) throw new IOException("The package does not contain the expected app.");
            await RunAsync("/usr/bin/ditto", "stage-bundle", ct, contained, staged).ConfigureAwait(false);
            var stagedSignature = await ReadBundleSignatureAsync(staged, "staged", ct).ConfigureAwait(false);
            if (!CanReplaceSignature(installedSignature, stagedSignature))
                throw new IOException("The update bundle was not signed by the installed developer.");
            var stagedRequirement = CreateBundleRequirement(stagedSignature);
            await VerifyBundleAsync(staged, expectedVersion, stagedRequirement, "staged", ct).ConfigureAwait(false);
            await using (var executable = File.OpenRead(Path.Combine(staged, "Contents", "MacOS", BundleExecutable)))
            {
                var header = new byte[8];
                await executable.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                if (!MatchesThinMachO(header, architecture))
                    throw new IOException("The update bundle has an unexpected architecture.");
            }
            // Preserve bundle attributes copied by ditto. This is a verified in-app
            // update, not a browser download: do not add or strip quarantine here.
            await RunAsync("/usr/bin/hdiutil", "unmount-dmg", ct, "detach", mount).ConfigureAwait(false);
            mountAttempted = false;
            File.Delete(copiedPackage);
            Directory.Delete(mount);
            var script = Path.Combine(directory, "apply.sh");
            await File.WriteAllTextAsync(script, SwapScript, ct).ConfigureAwait(false);
            prepared = true;
            return new(directory, target, installedRequirement, stagedRequirement, installedVersion.ToString(), expectedVersion.ToString());
        }
        finally
        {
            if (mountAttempted)
            {
                try
                {
                    using var detach = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await RunAsync("/usr/bin/hdiutil", "unmount-dmg", detach.Token, "detach", mount).ConfigureAwait(false);
                    mountAttempted = false;
                }
                catch (Exception) { /* Never recursively delete a directory which could still be mounted. */ }
            }
            if (!prepared && !mountAttempted) TryDelete(directory);
        }
    }

    internal readonly record struct BundleSignature(string CdHash, string? DeveloperTeam);

    private static async Task<BundleSignature> ReadBundleSignatureAsync(string app, string stage, CancellationToken ct) =>
        ReadBundleSignature(await RunAsync("/usr/bin/codesign", "read-" + stage + "-signature", ct,
            "-dv", "--verbose=4", app).ConfigureAwait(false))
        ?? throw new IOException("The app has no supported code signature.");

    internal static BundleSignature? ReadBundleSignature(string metadata)
    {
        var lines = metadata.Split('\n', StringSplitOptions.TrimEntries);
        string? Field(string prefix)
        {
            var fields = lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).Take(2).ToArray();
            return fields.Length == 1 ? fields[0][prefix.Length..] : null;
        }

        if (Field("Identifier=") != BundleIdentifier || Field("CDHash=") is not { Length: 40 } hash ||
            !hash.All(char.IsAsciiHexDigit)) return null;
        var team = Field("TeamIdentifier=");
        if (Field("Signature=") == "adhoc")
            return team is null or "not set" ? new(hash, null) : null;
        return team is { Length: 10 } && team.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)) &&
            lines.Any(l => l.StartsWith("Authority=Developer ID Application:", StringComparison.Ordinal))
            ? new(hash, team) : null;
    }

    // The official release DMG digest is the provenance check for ad-hoc builds.
    // A Developer ID baseline never silently accepts weaker or different signing.
    internal static bool CanReplaceSignature(BundleSignature installed, BundleSignature staged) =>
        installed.DeveloperTeam is null || installed.DeveloperTeam == staged.DeveloperTeam;

    // "=" selects inline codesign syntax. Separate requirements pin the exact
    // code directory validated at preparation instead of re-trusting any same-ID bundle.
    internal static string CreateBundleRequirement(BundleSignature signature)
    {
        var requirement = $"=identifier \"{BundleIdentifier}\" and cdhash H\"{signature.CdHash}\"";
        return signature.DeveloperTeam is { } team
            ? requirement + $" and anchor apple generic and certificate leaf[subject.OU] = \"{team}\""
            : requirement;
    }

    internal static bool MatchesThinMachO(ReadOnlySpan<byte> header, Architecture architecture) =>
        header.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xfeedfacf &&
        BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == (architecture switch
        {
            Architecture.Arm64 => 0x0100000cu, Architecture.X64 => 0x01000007u, _ => 0u
        }) && architecture is Architecture.Arm64 or Architecture.X64;

    private static async Task VerifyBundleAsync(string app, Version version, string requirement, string stage, CancellationToken ct)
    {
        if (!IsPlainEntry(app) || !IsPlainEntry(Path.Combine(app, "Contents", "MacOS", BundleExecutable)))
            throw new IOException("Missing executable in the update bundle.");
        await RunAsync("/usr/bin/codesign", "verify-" + stage + "-signature", ct, "--verify", "--deep", "--strict", app).ConfigureAwait(false);
        await RunAsync("/usr/bin/codesign", "verify-" + stage + "-identity", ct, "--verify", "--strict", "-R", requirement, app).ConfigureAwait(false);
        var actual = await RunAsync("/usr/libexec/PlistBuddy", "read-" + stage + "-version", ct, "-c", "Print :CFBundleShortVersionString",
            Path.Combine(app, "Contents", "Info.plist")).ConfigureAwait(false);
        if (actual.Trim() != version.ToString()) throw new IOException("The bundle version does not match the release.");
    }

    private static async Task<string> RunAsync(string file, string stage, CancellationToken ct, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the system updater tool.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var combined = await output.ConfigureAwait(false) + "\n" + await error.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new MacAppUpdateToolException(stage, process.ExitCode);
            return combined;
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync().ConfigureAwait(false); } }
            catch (Exception) { }
            throw;
        }
    }

    internal static void TryDelete(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // All paths are positional arguments, not interpolated shell source. Backup is
    // unique and on the same filesystem. Keep it if rollback itself cannot finish.
    internal const string SwapScript = """
        #!/bin/bash
        set -u
        dir=$1
        target=$2
        pid=$3
        old_requirement=$4
        new_requirement=$5
        old_version=$6
        new_version=$7
        opener=$8
        staged="$dir/new.app"
        backup="$dir/old.app"
        failed="$dir/failed.app"
        attempts=0
        while kill -0 "$pid" 2>/dev/null; do
            [ ! -e "$dir/cancel" ] || exit 0
            attempts=$((attempts + 1))
            [ "$attempts" -le 120 ] || exit 1
            /bin/sleep 1
        done
        [ -f "$dir/approved" ] && [ ! -e "$dir/cancel" ] || exit 1
        [ -d "$target" ] && [ ! -L "$target" ] || exit 1
        # Unexpected entries (including dangling links) keep the transaction
        # untouched. A truly missing stage can recover after verifying the old app.
        if [ -e "$staged" ] || [ -L "$staged" ]; then
            [ -d "$staged" ] && [ ! -L "$staged" ] || exit 1
        fi
        check_codesign=$9
        check_plist=${10}
        startup_token=${11}
        startup_timeout=${12}
        pending="$dir/pending-startup"
        starting="$dir/startup-initializing"
        ready="$dir/startup-ready"
        verify_bundle() {
            [ -d "$1" ] && [ ! -L "$1" ] &&
            "$check_codesign" --verify --deep --strict "$1" &&
                "$check_codesign" --verify --strict -R "$3" "$1" &&
                [ "$("$check_plist" -c 'Print :CFBundleShortVersionString' "$1/Contents/Info.plist")" = "$2" ]
        }
        reopen_old() { "$opener" -n "$target" >/dev/null 2>&1 || :; }
        clean_transaction() { /bin/rm -rf "$dir"; }
        [ ! -e "$backup" ] && [ ! -L "$backup" ] && [ ! -e "$failed" ] && [ ! -L "$failed" ] || exit 1
        if [ ! -e "$staged" ] && [ ! -L "$staged" ]; then
            verify_bundle "$target" "$old_version" "$old_requirement" || exit 1
            reopen_old; clean_transaction; exit 1
        fi
        if ! verify_bundle "$target" "$old_version" "$old_requirement" ||
            ! verify_bundle "$staged" "$new_version" "$new_requirement"; then
            reopen_old; clean_transaction; exit 1
        fi
        startup_value=$(printf '%s\n%s\n%s' "$startup_token" "$new_version" "$target")
        # These markers are under our mode 0700 sibling transaction directory.
        if ! { [ ! -e "$pending" ] && [ ! -L "$pending" ] &&
            [ ! -e "$starting" ] && [ ! -L "$starting" ] &&
            [ ! -e "$ready" ] && [ ! -L "$ready" ] &&
            printf '%s\n' "$startup_value" > "$pending"; }; then
            reopen_old; clean_transaction; exit 1
        fi
        if ! /bin/mv "$target" "$backup"; then reopen_old; clean_transaction; exit 1; fi
        if ! /bin/mv "$staged" "$target"; then
            if /bin/mv "$backup" "$target"; then reopen_old; clean_transaction; fi
            exit 1
        fi
        matches_marker() {
            [ -f "$1" ] && [ ! -L "$1" ] && [ "$(cat "$1")" = "$startup_value" ]
        }
        acknowledged() { matches_marker "$starting" && matches_marker "$ready"; }

        # Only the app, not Launch Services, can report readiness. The launcher
        # exit status cannot prove the new process never started or used its DB.
        "$opener" -n "$target" --args --libercode-update-startup "${dir##*/}" "$startup_token" >/dev/null 2>&1 &
        attempts=0
        while ! acknowledged; do
            if [ "$attempts" -ge "$startup_timeout" ]; then
                # This is only the Launch Services request, not the app.
                kill %1 2>/dev/null || :
                # Keep both bundles. Never downgrade after an uncertain launch
                # or after the replacement may have touched the user database.
                printf '%s\n' startup-unconfirmed > "$dir/startup-unconfirmed"
                exit 1
            fi
            attempts=$((attempts + 1))
            /bin/sleep 1
        done
        kill %1 2>/dev/null || :
        clean_transaction
        """;
}

/// <summary>Safe diagnostic context without command output or local paths.</summary>
public sealed class MacAppUpdateToolException : IOException
{
    internal MacAppUpdateToolException(string stage, int exitCode) : base("A system updater tool failed.")
        => (Stage, ExitCode) = (stage, exitCode);

    public string Stage { get; }
    public int ExitCode { get; }
}

public sealed class PreparedMacAppUpdate : IDisposable
{
    private readonly string _directory;
    private readonly string _target;
    private readonly string _installedRequirement;
    private readonly string _stagedRequirement;
    private readonly string _oldVersion;
    private readonly string _newVersion;
    private bool _launched;
    private bool _approved;
    private Process? _process;

    internal PreparedMacAppUpdate(string directory, string target, string installedRequirement, string stagedRequirement,
        string oldVersion, string newVersion) =>
        (_directory, _target, _installedRequirement, _stagedRequirement, _oldVersion, _newVersion) =
            (directory, target, installedRequirement, stagedRequirement, oldVersion, newVersion);

    public void Start()
    {
        if (_launched) throw new InvalidOperationException("The updater was already started.");
        var start = new ProcessStartInfo(MacAppUpdateInstaller.SwapShell) { UseShellExecute = false, WorkingDirectory = _directory };
        foreach (var arg in new[] { Path.Combine(_directory, "apply.sh"), _directory, _target,
                     Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     _installedRequirement, _stagedRequirement, _oldVersion, _newVersion, "/usr/bin/open", "/usr/bin/codesign", "/usr/libexec/PlistBuddy",
                     Guid.NewGuid().ToString("N"), MacAppUpdateInstaller.StartupTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        _process = Process.Start(start) ?? throw new IOException("Could not start the update handoff.");
        _launched = true;
    }

    public void ApproveOnExit()
    {
        if (!_launched || _process?.HasExited != false) return;
        // Exit events must not throw after the database and draft flush ran.
        try
        {
            using (File.Create(Path.Combine(_directory, "approved"))) { }
            _approved = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_launched && !_approved)
        {
            // The only child we stop is our unapproved updater.
            try { if (_process?.HasExited == false) _process.Kill(); }
            catch (Exception) { }
        }
        _process?.Dispose();
        if (!_approved) MacAppUpdateInstaller.TryDelete(_directory);
    }
}
