using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LiberCode.Core.Updates;

/// <summary>Explicit macOS handoff. Never downloads, elevates privileges or removes quarantine.</summary>
public static class MacAppUpdateInstaller
{
    public const string BundleIdentifier = "dev.libercode.app";
    private const string BundleExecutable = "LiberCode";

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

    // Read-only UI preflight; preparation and handoff still verify the signatures in full.
    public static async Task<bool> HasDeveloperIdAsync(string target, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || target != FindInstalledTarget(Environment.ProcessPath,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) return false;
        return await ReadBundleDeveloperTeamAsync(target, "read-installed-signature", ct).ConfigureAwait(false) is not null;
    }

    private static async Task<string?> ReadBundleDeveloperTeamAsync(string app, string stage, CancellationToken ct) =>
        ReadDeveloperTeam(await RunAsync("/usr/bin/codesign", stage, ct, "-dv", "--verbose=4", app).ConfigureAwait(false));

    public static async Task<PreparedMacAppUpdate> PrepareAsync(string target, string package,
        Version installedVersion, Version expectedVersion, byte[] digest, long expectedSize, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || target != FindInstalledTarget(Environment.ProcessPath,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
            expectedVersion <= installedVersion || digest.Length != 32 || expectedSize <= 0)
            throw new IOException("The installed bundle cannot be updated in place.");

        var directory = Path.Combine(Path.GetDirectoryName(target)!, ".libercode-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var mount = Path.Combine(directory, "mount");
        var copiedPackage = Path.Combine(directory, "verified.dmg");
        var staged = Path.Combine(directory, "new.app");
        var mountAttempted = false;
        var prepared = false;
        try
        {
            var team = await ReadBundleDeveloperTeamAsync(target, "read-installed-signature", ct).ConfigureAwait(false) ??
                throw new MacAppUpdateManualInstallException();
            var requirement = CreateInlineDeveloperIdRequirement(team);
            await VerifyBundleAsync(target, installedVersion, requirement, "installed", ct).ConfigureAwait(false);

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
            var stagedTeam = await ReadBundleDeveloperTeamAsync(staged, "read-staged-signature", ct).ConfigureAwait(false);
            if (stagedTeam is null) throw new MacAppUpdateManualInstallException();
            if (stagedTeam != team) throw new IOException("The update bundle was not signed by the installed developer.");
            await VerifyBundleAsync(staged, expectedVersion, requirement, "staged", ct).ConfigureAwait(false);
            await using (var executable = File.OpenRead(Path.Combine(staged, "Contents", "MacOS", BundleExecutable)))
            {
                var header = new byte[8];
                await executable.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                if (!MatchesThinMachO(header, RuntimeInformation.ProcessArchitecture))
                    throw new IOException("The update bundle has an unexpected architecture.");
            }
            await RunAsync("/usr/bin/xattr", "quarantine-staged", ct, "-w", "com.apple.quarantine",
                $"0081;{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x};LiberCode;", staged).ConfigureAwait(false);
            await RunAsync("/usr/bin/hdiutil", "unmount-dmg", ct, "detach", mount).ConfigureAwait(false);
            mountAttempted = false;
            File.Delete(copiedPackage);
            Directory.Delete(mount);
            var script = Path.Combine(directory, "apply.sh");
            await File.WriteAllTextAsync(script, SwapScript, ct).ConfigureAwait(false);
            prepared = true;
            return new(directory, target, requirement, installedVersion.ToString(), expectedVersion.ToString());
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

    // codesign -R treats its argument as a filename unless it starts with '='.
    // Pass this complete argument unchanged during preparation and the final shell verification.
    internal static string CreateInlineDeveloperIdRequirement(string team) =>
        $"=anchor apple generic and identifier \"{BundleIdentifier}\" and certificate leaf[subject.OU] = \"{team}\"";

    internal static string? ReadDeveloperTeam(string metadata)
    {
        var lines = metadata.Split('\n', StringSplitOptions.TrimEntries);
        var teams = lines.Where(l => l.StartsWith("TeamIdentifier=", StringComparison.Ordinal)).ToArray();
        var team = teams.Length == 1 ? teams[0]["TeamIdentifier=".Length..] : null;
        return team is { Length: 10 } && team.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)) &&
            lines.Any(l => l.StartsWith("Authority=Developer ID Application:", StringComparison.Ordinal)) ? team : null;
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
        await RunAsync("/usr/bin/codesign", "verify-" + stage + "-signature", ct, "--verify", "--deep", "--strict", "-R", requirement, app).ConfigureAwait(false);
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
        #!/bin/sh
        set -u
        dir=$1
        target=$2
        pid=$3
        requirement=$4
        old_version=$5
        new_version=$6
        opener=$7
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
        [ -d "$target" ] && [ ! -L "$target" ] && [ -d "$staged" ] && [ ! -L "$staged" ] || exit 1
        check_codesign=$8
        check_plist=$9
        verify_bundle() {
            "$check_codesign" --verify --deep --strict -R "$requirement" "$1" &&
                [ "$("$check_plist" -c 'Print :CFBundleShortVersionString' "$1/Contents/Info.plist")" = "$2" ]
        }
        reopen_old() { "$opener" -n "$target" >/dev/null 2>&1 || :; }
        clean_transaction() { /bin/rm -rf "$dir"; }
        [ ! -e "$backup" ] && [ ! -L "$backup" ] && [ ! -e "$failed" ] && [ ! -L "$failed" ] || exit 1
        if ! verify_bundle "$target" "$old_version" || ! verify_bundle "$staged" "$new_version"; then
            reopen_old; clean_transaction; exit 1
        fi
        if ! /bin/mv "$target" "$backup"; then reopen_old; clean_transaction; exit 1; fi
        if ! /bin/mv "$staged" "$target"; then
            if /bin/mv "$backup" "$target"; then reopen_old; clean_transaction; fi
            exit 1
        fi
        if ! "$opener" -n "$target"; then
            if /bin/mv "$target" "$failed" && /bin/mv "$backup" "$target"; then reopen_old; clean_transaction; fi
            exit 1
        fi
        clean_transaction
        """;
}

/// <summary>At least one bundle has no Developer ID; do not perform an in-place swap.</summary>
public sealed class MacAppUpdateManualInstallException : IOException
{
    internal MacAppUpdateManualInstallException() : base("Developer ID is required for in-place updates.") { }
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
    private readonly string _requirement;
    private readonly string _oldVersion;
    private readonly string _newVersion;
    private bool _launched;
    private bool _approved;
    private Process? _process;

    internal PreparedMacAppUpdate(string directory, string target, string requirement, string oldVersion, string newVersion) =>
        (_directory, _target, _requirement, _oldVersion, _newVersion) = (directory, target, requirement, oldVersion, newVersion);

    public void Start()
    {
        if (_launched) throw new InvalidOperationException("The updater was already started.");
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = _directory };
        foreach (var arg in new[] { Path.Combine(_directory, "apply.sh"), _directory, _target,
                     Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     _requirement, _oldVersion, _newVersion, "/usr/bin/open", "/usr/bin/codesign", "/usr/libexec/PlistBuddy" })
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
