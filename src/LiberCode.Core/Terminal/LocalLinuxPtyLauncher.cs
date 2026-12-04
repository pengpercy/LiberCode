using System.ComponentModel;
using System.Diagnostics;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Terminal;

public enum LocalLinuxPtyLaunchStatus { NotRequested, NonLocal, InvalidWorkingDirectory, Unavailable, Ready }

public sealed record LocalLinuxPtyLaunchResult(LocalLinuxPtyLaunchStatus Status, LocalLinuxPtyLaunchPlan? Plan = null);

/// <summary>
/// A verified Linux local PTY route, with no caller-controlled shell, command
/// line, environment startup script, or terminal log destination.
/// </summary>
public sealed class LocalLinuxPtyLaunchPlan
{
    internal LocalLinuxPtyLaunchPlan(string workingDirectory) => WorkingDirectory = workingDirectory;
    public string WorkingDirectory { get; }

    internal ProcessStartInfo CreateStartInfo() =>
        LocalLinuxPtyLauncher.ScriptStartInfo(WorkingDirectory, "exec /bin/sh -i");
}

/// <summary>
/// Optional util-linux PTY backend for a local Linux process. The terminal
/// surface remains line-oriented; this does not add a VT renderer or resize API.
/// </summary>
public sealed class LocalLinuxPtyLauncher
{
    private const string Script = "/usr/bin/script";
    private const string Shell = "/bin/sh";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    public async Task<LocalLinuxPtyLaunchResult> PrepareAsync(string workingDirectory, bool optedIn,
        string? remoteHost = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!optedIn) return new(LocalLinuxPtyLaunchStatus.NotRequested);
        if (remoteHost is not null) return new(LocalLinuxPtyLaunchStatus.NonLocal);
        if (!Path.IsPathFullyQualified(workingDirectory) || workingDirectory.Any(char.IsControl) ||
            !Directory.Exists(workingDirectory))
            return new(LocalLinuxPtyLaunchStatus.InvalidWorkingDirectory);
        if (!OperatingSystem.IsLinux() || !File.Exists(Script) || !File.Exists(Shell))
            return new(LocalLinuxPtyLaunchStatus.Unavailable);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            // BSD and util-linux script use incompatible command syntaxes.
            // Resolve the implementation and prove the host can allocate a
            // PTY without running project code or probing in the workspace.
            var versionStart = BaseStartInfo("/");
            versionStart.ArgumentList.Add("--version");
            var version = await ProjectMachine.RunProcessAsync(versionStart, "", timeout.Token).ConfigureAwait(false);
            if (version.ExitCode != 0 ||
                !version.StdOut.StartsWith("script from util-linux ", StringComparison.Ordinal))
                return new(LocalLinuxPtyLaunchStatus.Unavailable);

            var allocation = await ProjectMachine.RunProcessAsync(
                ScriptStartInfo("/", "test -t 0 && test -t 1 && test -t 2"), "", timeout.Token)
                .ConfigureAwait(false);
            if (allocation.ExitCode != 0) return new(LocalLinuxPtyLaunchStatus.Unavailable);

            return new(LocalLinuxPtyLaunchStatus.Ready, new(workingDirectory));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(LocalLinuxPtyLaunchStatus.Unavailable);
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException
            or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return new(LocalLinuxPtyLaunchStatus.Unavailable);
        }
    }

    internal static ProcessStartInfo ScriptStartInfo(string directory, string fixedCommand)
    {
        var start = BaseStartInfo(directory);
        foreach (var arg in new[] { "--quiet", "--return", "--flush", "--echo", "never", "--command", fixedCommand, "/dev/null" })
            start.ArgumentList.Add(arg);
        return start;
    }

    private static ProcessStartInfo BaseStartInfo(string directory)
    {
        var start = new ProcessStartInfo(Script) { WorkingDirectory = directory };
        // sh -i may read ENV and some shells react to startup variables or
        // exported functions. Use an allowlist rather than trying to enumerate
        // them; the default redirected terminal's environment is unchanged.
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/bin:/bin";
        start.Environment["SHELL"] = Shell;
        start.Environment["LANG"] = "C.UTF-8";
        start.Environment["TERM"] = "dumb";
        start.Environment["PS1"] = "";
        start.Environment["PS2"] = "";
        if (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home &&
            Path.IsPathFullyQualified(home))
            start.Environment["HOME"] = home;
        return start;
    }
}
