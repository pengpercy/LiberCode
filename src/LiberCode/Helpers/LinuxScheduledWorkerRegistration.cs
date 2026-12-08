namespace LiberCode.Helpers;

/// <summary>Fixed, explicit per-user systemd registration for the stable Debian package only.</summary>
internal sealed class LinuxScheduledWorkerRegistration(string home,
    Func<IReadOnlyList<string>, CancellationToken, Task<int>> control,
    Func<string, string, CancellationToken, Task<bool>> loadedUnitMatches)
{
    internal const string InstalledExecutable = "/opt/LiberCode/LiberCode";
    internal const string Service = ScheduledWorkerRegistration.Label + ".service";
    internal const string Timer = ScheduledWorkerRegistration.Label + ".timer";
    internal const string MarkerSuffix = ".scheduled-worker-linux-opt-in";
    private const string ServiceContent = "[Unit]\nDescription=LiberCode scheduled worker\n\n[Service]\nType=oneshot\n" +
        "ExecStart=" + InstalledExecutable + " " + ScheduledWorkerBootstrap.Argument + "\nTimeoutStartSec=16min\n";
    private const string TimerContent = "[Unit]\nDescription=LiberCode scheduled worker timer\n\n[Timer]\n" +
        "OnActiveSec=60s\nOnUnitInactiveSec=60s\nAccuracySec=1s\nPersistent=false\nUnit=" + Service + "\n\n[Install]\nWantedBy=timers.target\n";

    private readonly string _userUnits = Path.Combine(home, ".config", "systemd", "user");

    internal static LinuxScheduledWorkerRegistration ForCurrentUser(string home) =>
        new(home, ScheduledWorkerRegistration.RunSystemctlAsync, ScheduledWorkerRegistration.SystemdUnitMatchesAsync);

    internal bool HasUnits => SafeDirectory() && (IsExact(Service, ServiceContent) || IsExact(Timer, TimerContent));
    internal bool IsRegistered => SafeDirectory() && IsExact(Service, ServiceContent) && IsExact(Timer, TimerContent);

    internal async Task ChangeAsync(bool enabled, CancellationToken token)
    {
        if (!SafeDirectory()) throw new IOException("Untrusted systemd user unit directory.");
        VerifyFile(Service, ServiceContent);
        VerifyFile(Timer, TimerContent);
        if (enabled)
        {
            await RequireAsync(["show", "--property=Version", "--value"], token);
            Directory.CreateDirectory(_userUnits);
            if (!SafeDirectory()) throw new IOException("Untrusted systemd user unit directory.");
            WriteMissing(Service, ServiceContent);
            WriteMissing(Timer, TimerContent);
            await RequireAsync(["daemon-reload"], token);
            await VerifyLoadedUnitsAsync(token);
            await RequireAsync(["enable", "--now", Timer], token);
            await RequireAsync(["is-active", "--quiet", Timer], token);
        }
        else if (HasUnits)
        {
            // Revoke the database marker first (caller), then remove the trigger and stop an active pass.
            // Keep owned unit files on uncertain cleanup so the user can retry.
            var hasService = IsExact(Service, ServiceContent);
            var hasTimer = IsExact(Timer, TimerContent);
            if (hasService) await VerifyLoadedUnitAsync(Service, token);
            if (hasTimer) await VerifyLoadedUnitAsync(Timer, token);
            if (hasTimer) await RequireAsync(["disable", "--now", Timer], token);
            if (hasService) await RequireAsync(["stop", Service], token);
            VerifyFile(Service, ServiceContent);
            VerifyFile(Timer, TimerContent);
            File.Delete(Path.Combine(_userUnits, Timer));
            File.Delete(Path.Combine(_userUnits, Service));
            await RequireAsync(["daemon-reload"], token);
        }
    }

    private async Task VerifyLoadedUnitsAsync(CancellationToken token)
    {
        foreach (var name in new[] { Service, Timer })
            await VerifyLoadedUnitAsync(name, token);
    }

    private async Task VerifyLoadedUnitAsync(string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await loadedUnitMatches(name, Path.Combine(_userUnits, name), token))
            throw new IOException("Systemd resolved a different worker unit or a drop-in override.");
        token.ThrowIfCancellationRequested();
    }

    private async Task RequireAsync(IReadOnlyList<string> arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (await control(arguments, token) != 0) throw new IOException("User systemd operation did not succeed.");
        token.ThrowIfCancellationRequested();
    }

    private void WriteMissing(string name, string expected)
    {
        VerifyFile(name, expected);
        if (!IsExact(name, expected))
            ScheduledWorkerRegistration.WritePrivateFile(Path.Combine(_userUnits, name), expected, overwrite: false);
    }

    private void VerifyFile(string name, string expected)
    {
        var file = new FileInfo(Path.Combine(_userUnits, name));
        if (file.LinkTarget is not null || Directory.Exists(file.FullName) || file.Exists && !IsExact(name, expected))
            throw new IOException("The systemd unit already exists with unrelated contents.");
    }

    private bool IsExact(string name, string expected)
    {
        try
        {
            var file = new FileInfo(Path.Combine(_userUnits, name));
            return file.LinkTarget is null && file.Exists && file.Length == expected.Length &&
                string.Equals(File.ReadAllText(file.FullName), expected, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool SafeDirectory()
    {
        try
        {
            for (var directory = new DirectoryInfo(_userUnits); directory is not null; directory = directory.Parent)
                if (directory.LinkTarget is not null || File.Exists(directory.FullName)) return false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
