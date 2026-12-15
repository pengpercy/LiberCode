using System.Diagnostics;
using System.Text.RegularExpressions;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Core.Terminal;

namespace LiberCode.Providers;

public sealed record RemoteProviderExecution(string Host, string Directory)
{
    internal RegisteredRemoteAcp? AcpBinding { get; init; }
}

public sealed partial class ProviderSetup
{
    public static bool IsValidSshHost(string host) => SshTarget().IsMatch(host);

    public async Task<bool> CheckSshConnectionAsync(string host, CancellationToken cancellationToken)
    {
        if (!IsValidSshHost(host) || FindCommand("ssh") is not { } ssh) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var result = await RunAsync(new(ssh, [], new Dictionary<string, string>()),
            [.. SshArguments(host, interactive: false), "true"], timeout.Token);
        return result.ExitCode == 0;
    }

    public static ProviderLaunch? CreateSshTerminal(string host) => IsValidSshHost(host) && FindCommand("ssh") is { } ssh
        ? new(ssh, SshArguments(host, interactive: true), new Dictionary<string, string>()) : null;

    public static ControlledSshPtyPlan? PrepareControlledSshProjectTerminal(string host, string directory, bool registered) =>
        registered && IsValidSshHost(host) && FindCommand("ssh") is { } ssh
            ? ControlledSshPtyPlan.Prepare(ssh, UserHome, host, directory, registered: true) : null;

    public static ProjectMachine ProjectMachineFor(string? host) => string.IsNullOrEmpty(host) ? ProjectMachine.Local :
        new ProjectMachine(host, (directory, executable, arguments, input, environment, token) =>
        {
            VerifyProjectHost(host);
            var start = new ProcessStartInfo(executable);
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            return ProjectMachine.RunProcessAsync(WrapRemote(start,
                new ProviderLaunch(executable, [], environment ?? new Dictionary<string, string>(), new(host, directory))), input, token);
        });

    public static ProcessStartInfo StartSshProjectShell(string host, string directory)
    {
        VerifyProjectHost(host);
        var start = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true };
        start.ArgumentList.Add("-s");
        return WrapRemote(start, new ProviderLaunch("/bin/sh", [], new Dictionary<string, string>(), new(host, directory)));
    }

    private static void VerifyProjectHost(string host)
    {
        if (!IsValidSshHost(host)) throw new InvalidOperationException("Invalid SSH device.");
    }

    private ProviderLaunch? CreateRemoteLaunch(ProviderInstanceInfo instance, bool forTurn)
    {
        var config = instance.Configuration!;
        if (!IsValidSshHost(config.RemoteHost) || FindCommand("ssh") is null) return null;
        var executable = config.BinaryPath.Length > 0 ? config.BinaryPath : DefaultExecutable(instance.Driver);
        if (executable.Length == 0) return null;
        var args = new List<string>();
        if (instance.Driver == ProviderDriverKind.Antigravity) args.Add("acp");
        if (forTurn || instance.Driver == ProviderDriverKind.AcpRegistry) args.AddRange(ParseArguments(config.LaunchArguments));
        var environment = new Dictionary<string, string>();
        if (forTurn && config.AutoCompactWindow is { Length: > 0 } window)
            environment["CLAUDE_CODE_AUTO_COMPACT_WINDOW"] = window;
        if (config.HomePath.Length > 0 && instance.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude)
            environment[instance.Driver == ProviderDriverKind.Codex ? "CODEX_HOME" : "CLAUDE_CONFIG_DIR"] = config.HomePath;
        return new ProviderLaunch(executable, args, environment, new(config.RemoteHost, config.RemoteWorkingDirectory));
    }

    internal static async Task<(ProviderLaunch? Launch, ProviderHealth Health)> ResolveRemoteProviderAsync(ProviderLaunch launch, CancellationToken ct)
    {
        if (launch.Remote is not { } remote || FindCommand("ssh") is not { } ssh) return (null, ProviderHealth.RemoteUnavailable);
        var script = RemotePathSetup + $"cd {RemotePath(remote.Directory)} || exit 2; command -v {RemotePath(launch.Executable)} && pwd -P";
        var result = await RunAsync(new(ssh, [], new Dictionary<string, string>()),
            [.. SshArguments(remote.Host, interactive: false), "/bin/sh -c " + ShellToken(script)], ct);
        if (result.ExitCode == 255) return (null, ProviderHealth.RemoteUnavailable);
        if (result.ExitCode == 2) return (null, ProviderHealth.Misconfigured);
        var lines = result.Output.TrimEnd().Split('\n');
        if (result.ExitCode != 0 || lines.Length < 2) return (null, ProviderHealth.Missing);
        var executable = lines[^2].TrimEnd('\r');
        var directory = lines[^1].TrimEnd('\r');
        if (!executable.StartsWith('/') || !directory.StartsWith('/')) return (null, ProviderHealth.Unverified);
        return (launch with { Executable = executable, Remote = remote with { Directory = directory } }, ProviderHealth.Ready);
    }

    public async Task<ProviderLaunch?> PrepareTurnLaunchAsync(ProviderInstanceInfo instance, string secret, CancellationToken ct,
        ProviderDevice? registeredAcpDevice = null, string? registeredAcpProjectDirectory = null)
    {
        if (instance.Configuration is { } config && Validate(instance.Driver, config, secret) is { } error)
            throw new InvalidOperationException(error);
        if (instance.Driver == ProviderDriverKind.OpenCode && instance.Configuration is { ServerUrl.Length: > 0, RemoteHost.Length: 0 })
            return new("opencode", [], new Dictionary<string, string> { ["OPENCODE_SERVER_PASSWORD"] = secret });
        var launch = CreateLaunch(instance, secret);
        if (launch?.Remote is null)
        {
            if (launch is not null && instance.Driver == ProviderDriverKind.Cursor && instance.Configuration?.LoginMethod == "sdk")
                await VerifyCursorSdkRuntimeAsync(launch with { Arguments = [] }, ct);
            return launch;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var remotePreview = instance.Driver == ProviderDriverKind.AcpRegistry && instance.Configuration?.AcpV2Preview == true;
        if (remotePreview && (registeredAcpProjectDirectory is null || registeredAcpDevice is null))
            throw new InvalidOperationException("SSH ACP v2 预览需要使用已登记设备上的项目目录。");
        var (resolved, status) = remotePreview
            ? await ResolveRegisteredRemoteAcpAsync(launch, registeredAcpDevice, registeredAcpProjectDirectory, timeout.Token)
            : await ResolveRemoteProviderAsync(launch, timeout.Token);
        return resolved ?? throw new InvalidOperationException(status switch
        {
            ProviderHealth.RemoteUnavailable => "无法连接 SSH 设备。请检查设备状态或 SSH 信任设置。",
            ProviderHealth.Misconfigured => "远程工作目录不可用。",
            _ => "远程设备上的提供方不可用。"
        });
    }

    internal static ProcessStartInfo WrapRemote(ProcessStartInfo start, ProviderLaunch? launch)
    {
        if (launch?.Remote is not { } remote) return start;
        if (remote.AcpBinding is { } registered) return WrapRegisteredRemoteAcp(start, launch, registered);
        var ssh = FindCommand("ssh") ?? throw new InvalidOperationException("OpenSSH is not installed.");
        var command = BuildRemoteCommand(remote, launch.Executable, start.ArgumentList, launch.Environment);
        start.ArgumentList.Clear();
        foreach (var arg in SshArguments(remote.Host, interactive: false)) start.ArgumentList.Add(arg);
        start.ArgumentList.Add(command);
        start.FileName = ssh;
        start.WorkingDirectory = UserHome;
        foreach (var key in launch.Environment.Keys) start.Environment.Remove(key);
        return start;
    }

    public static ProviderLaunch? WrapRemoteLogin(ProviderLaunch launch)
    {
        if (launch.Remote is not { } remote) return launch;
        var terminal = CreateSshTerminal(remote.Host);
        if (terminal is null) return null;
        return terminal with
        {
            Arguments = [.. terminal.Arguments, BuildRemoteCommand(remote, launch.Executable, launch.Arguments, launch.Environment)]
        };
    }

    private const string RemotePathSetup = "export PATH=\"$PATH:$HOME/.local/bin:$HOME/.local/share/mise/shims:$HOME/.opencode/bin:$HOME/.cargo/bin:/opt/homebrew/bin:/usr/local/bin\"; ";

    private static string BuildRemoteCommand(RemoteProviderExecution remote, string executable, IEnumerable<string> args,
        IReadOnlyDictionary<string, string> environment)
    {
        // SSH transports an argv string. Quote every value at the POSIX shell boundary.
        var env = string.Join(' ', environment.Select(pair => pair.Key + "=" + ((pair.Key is "CODEX_HOME" or "CLAUDE_CONFIG_DIR") && pair.Value.Length > 0
            ? RemotePath(pair.Value) : ShellToken(pair.Value))));
        var command = string.Join(' ', args.Select(ShellToken).Prepend(RemotePath(executable)));
        return "/bin/sh -c " + ShellToken(RemotePathSetup + $"cd {RemotePath(remote.Directory)} || exit 2; {env} exec {command}");
    }

    private static string RemotePath(string value) => value is "" or "~" ? "\"$HOME\""
        : value.StartsWith("~/", StringComparison.Ordinal) ? "\"$HOME\"/" + ShellToken(value[2..]) : ShellToken(value);

    private static string ShellToken(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string[] SshArguments(string host, bool interactive) => interactive
        ? ["-tt", "--", host]
        : ["-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=8", "--", host];

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}@)?[A-Za-z0-9][A-Za-z0-9_.-]{0,252}\z")]
    private static partial Regex SshTarget();
}
