using System.Diagnostics;
using LiberCode.Contracts;

namespace LiberCode.Providers;

internal sealed record RegisteredRemoteAcp(string Host, string Directory, string Executable, string SshExecutable, IReadOnlyList<string> Arguments);

public sealed partial class ProviderSetup
{
    // The synthetic transport does not replace any machine- or provider-wide executable.
    internal string? RemoteAcpFixtureSsh { get; init; }

    private const string AcpRemoteReceipt = "LIBERCODE_REMOTE_ACP_1";

    internal static bool IsCanonicalRemoteAcpPath(string path) =>
        path is { Length: > 0 and <= 4096 } && path[0] == '/' &&
        (path == "/" || !path.EndsWith('/')) && !path.Any(char.IsControl) &&
        !path.Contains("//", StringComparison.Ordinal) &&
        !path.Split('/').Skip(1).Any(segment => segment is "." or "..");

    internal static bool IsRegisteredRemoteAcpTurn(ProviderLaunch launch, string directory,
        ProviderConfiguration? configuration) =>
        launch.Remote is { AcpBinding: { } bound } && bound.Host == configuration?.RemoteHost &&
        bound.Host == launch.Remote.Host && bound.Directory == launch.Remote.Directory && bound.Directory == directory &&
        launch.Executable == bound.Executable && launch.Arguments.SequenceEqual(bound.Arguments, StringComparer.Ordinal) &&
        IsCanonicalRemoteAcpPath(directory) &&
        launch.Environment.Count == 0;

    internal async Task<(ProviderLaunch? Launch, ProviderHealth Health)> ResolveRegisteredRemoteAcpAsync(
        ProviderLaunch launch, ProviderDevice? device, string? projectDirectory, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (launch.Remote is not { } remote || device is null || device.Host != remote.Host ||
            !IsValidSshHost(remote.Host) || launch.Environment.Count != 0 ||
            projectDirectory is not null &&
                (remote.Directory != projectDirectory || !IsCanonicalRemoteAcpPath(projectDirectory)) ||
            remote.Directory.Length > 4096 || remote.Directory.StartsWith('-') || remote.Directory.Any(char.IsControl) || launch.Executable is not { Length: > 0 and <= 4096 } ||
            launch.Executable.Any(char.IsControl) || launch.Executable.StartsWith('-'))
            return (null, ProviderHealth.Misconfigured);

        var ssh = RemoteAcpFixtureSsh ?? (OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe") : "/usr/bin/ssh");
        if (!Path.IsPathFullyQualified(ssh) || !File.Exists(ssh)) return (null, ProviderHealth.RemoteUnavailable);

        // Differentiate configured executable lookup from shell text. A fixed receipt, exact lines,
        // and canonical physical cwd are mandatory; shell banners and other unexpected output fail closed.
        var shell = RemotePathSetup + $"cd -P {RemotePath(remote.Directory)} || exit 2; " +
            $"lc_bin=$(command -v {RemotePath(launch.Executable)}) || exit 3; " +
            "case \"$lc_bin\" in /*) ;; *) exit 4;; esac; [ -f \"$lc_bin\" ] && [ -x \"$lc_bin\" ] || exit 3; " +
            $"printf '%s\\n' '{AcpRemoteReceipt}' \"$lc_bin\" \"$(pwd -P)\"";
        var info = new ProcessStartInfo(ssh)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        ConfigureRegisteredRemoteAcpProcess(info, ssh, remote.Host, "/bin/sh -c " + ShellToken(shell));
        using var process = Process.Start(info) ?? throw new IOException("Could not start registered SSH transport.");
        using var stop = ct.Register(() => ProviderProcess.Stop(process));
        process.StandardInput.Close();
        var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        try
        {
            var output = new ProviderStartupFrameReader(process.StandardOutput, maximumCharacters: 4096);
            var receipt = await output.ReadStartupLineAsync(ct);
            var executable = await output.ReadStartupLineAsync(ct);
            var directory = await output.ReadStartupLineAsync(ct);
            var unexpected = await output.ReadStartupLineAsync(ct);
            await process.WaitForExitAsync(ct);
            await diagnostics;
            if (process.ExitCode != 0) return (null, process.ExitCode switch
            {
                2 => ProviderHealth.Misconfigured,
                3 => ProviderHealth.Missing,
                255 => ProviderHealth.RemoteUnavailable,
                _ => ProviderHealth.Unverified
            });
            if (receipt != AcpRemoteReceipt || unexpected is not null || executable is null || directory is null ||
                !IsCanonicalRemoteAcpPath(executable) || !IsCanonicalRemoteAcpPath(directory))
                return (null, ProviderHealth.Unverified);
            if (projectDirectory is not null && directory != projectDirectory)
                return (null, ProviderHealth.Misconfigured);
            return (launch with
            {
                Executable = executable,
                Remote = remote with { Directory = directory, AcpBinding = new(remote.Host, directory, executable, ssh, launch.Arguments.ToArray()) }
            }, ProviderHealth.Ready);
        }
        finally { ProviderProcess.Stop(process); }
    }

    private static ProcessStartInfo WrapRegisteredRemoteAcp(ProcessStartInfo start, ProviderLaunch launch,
        RegisteredRemoteAcp registration)
    {
        if (launch.Remote is not { } remote || registration.Directory != remote.Directory ||
            registration.Host != remote.Host || registration.Executable != launch.Executable ||
            !registration.Arguments.SequenceEqual(start.ArgumentList, StringComparer.Ordinal) ||
            !IsValidSshHost(remote.Host) || launch.Environment.Any(pair => pair is not { Key: "BROWSER", Value: "/usr/bin/false" }))
            throw new InvalidOperationException("Registered ACP execution scope changed.");

        // No SSH interpolation, local environment, forwarding, local attachment, or local MCP.
        // Recheck the prepared physical directory on the very connection that starts the provider.
        var cwd = ShellToken(registration.Directory);
        var command = string.Join(' ', start.ArgumentList.Select(ShellToken).Prepend(ShellToken(registration.Executable)));
        var browser = launch.Environment.ContainsKey("BROWSER") ? "BROWSER='/usr/bin/false' " : "";
        var bootstrap = RemotePathSetup + $"cd -P {cwd} || exit 2; [ \"$(pwd -P)\" = {cwd} ] || exit 2; {browser}exec {command}";
        ConfigureRegisteredRemoteAcpProcess(start, registration.SshExecutable, remote.Host, "/bin/sh -c " + ShellToken(bootstrap));
        return start;
    }

    private static void ConfigureRegisteredRemoteAcpProcess(ProcessStartInfo start, string ssh, string host, string command)
    {
        start.FileName = ssh;
        start.WorkingDirectory = UserHome;
        start.Environment.Clear();
        start.Environment["HOME"] = UserHome;
        if (OperatingSystem.IsWindows())
        {
            var system = Environment.SystemDirectory;
            start.Environment["SystemRoot"] = Path.GetDirectoryName(system)!;
            start.Environment["PATH"] = string.Join(Path.PathSeparator, system, Path.Combine(system, "OpenSSH"));
        }
        else start.Environment["PATH"] = "/usr/bin:/bin";
        start.ArgumentList.Clear();
        foreach (var argument in new[] { "-T", "-a", "-x", "-o", "ClearAllForwardings=yes", "-o", "PermitLocalCommand=no",
            "-o", "SendEnv=-*", "-o", "ControlMaster=no", "-o", "ControlPath=none", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=8", "--", host, command })
            start.ArgumentList.Add(argument);
    }
}
