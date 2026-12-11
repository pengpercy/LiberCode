using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string AntigravityMissing = "未安装 Antigravity ACP 运行时。请在此环境安装，或指定自定义 ACP 可执行文件路径。Antigravity 应用、IDE 和 CLI 需要分别安装。";
    private const string AntigravityCustomMissing = "自定义 Antigravity 可执行文件不存在、不可执行，或不是 agy CLI。";
    private const string AntigravityUnchecked = "Antigravity 已安装。尚未检查 Google 账号访问权限。";
    private const string AntigravityUncheckedKey = "Antigravity 已安装。请使用 {0} 连接以加载模型。";
    private const string AntigravityRefreshSignIn = "请先在提供方设置中登录 Antigravity，再刷新模型。";
    private const string AntigravityRefreshFailure = "无法刷新 Antigravity 模型。原模型列表保持不变。";
    private const string AntigravitySocksRequired = "python-socks is required to use a SOCKS proxy";
    private const string AntigravityRefreshSocksFailure = "无法刷新 Antigravity 模型。原模型列表保持不变。Antigravity 报告：使用 SOCKS 代理需要 python-socks。";
    private const string AntigravityRefreshTimeout = "Antigravity 刷新模型超时。请重试或检查 Google 登录状态。";
    private const string AntigravityHealthFailure = "Antigravity 无法完成本地状态检查。";
    private const string AntigravityOldVersion = "Antigravity {0} 仅支持白名单内的编辑器，不支持 LiberCode。请将 {1} 处的 Antigravity 可执行文件更新到 1.5.1 或更高版本，然后重试。";
    private readonly ConcurrentDictionary<string, AntigravityPathCheck> _antigravityPathChecks = new();
    private sealed record AntigravityPathCheck(ProviderConfiguration Config, string Path, DateTime Modified, long Length,
        string Version, DateTimeOffset ValidUntil);

    private static string? AntigravityAuthLabel(ProviderConfiguration config) => config.LoginMethod switch
    {
        "gemini-api-key" => "Gemini API 密钥",
        "agent-platform" => "Agent Platform",
        _ => null
    };

    private static bool LooksLikeAntigravityCli(string executable) =>
        AntigravityExecutableName().IsMatch(Path.GetFileName(executable)) ||
        File.ResolveLinkTarget(executable, returnFinalTarget: true) is { Name: var name } && AntigravityExecutableName().IsMatch(name);

    public async Task<ProviderDetection> CheckAntigravityHealthAsync(ProviderInstanceInfo instance, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instance.Driver != ProviderDriverKind.Antigravity) throw new ArgumentException("Expected Antigravity.", nameof(instance));
        var config = instance.Configuration ?? new();
        string executable = "";
        string? version = null;
        var credentialLabel = AntigravityAuthLabel(config);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            if (Validate(instance.Driver, config, secret) is { } message)
                return Result(ProviderHealth.Misconfigured, message);
            if (config.RemoteHost.Length > 0)
            {
                // SSH providers are checked on their own device; this does not create remote profiles.
                var remoteLaunch = CreateRemoteLaunch(instance with { Configuration = config }, forTurn: false);
                if (remoteLaunch is null) return Result(ProviderHealth.RemoteUnavailable, null);
                var (resolved, health) = await ResolveRemoteProviderAsync(remoteLaunch, timeout.Token);
                if (resolved is null) return Result(health, health == ProviderHealth.Missing ? AntigravityMissing : null);
                executable = resolved.Executable;
                if (string.IsNullOrWhiteSpace(config.BinaryPath))
                    version = await ProbeAntigravityPathAsync(resolved, timeout.Token);
            }
            else
            {
                executable = FindExecutable(instance.Driver, config.BinaryPath) ?? "";
                if (executable.Length == 0 || !LooksLikeAntigravityCli(executable))
                    return Result(ProviderHealth.Missing, config.BinaryPath.Trim().Length == 0 ? AntigravityMissing : AntigravityCustomMissing);

                // Like T3, an explicitly chosen launcher is resolved but not executed during health checks.
                if (config.BinaryPath.Trim().Length == 0)
                {
                    var file = new FileInfo(executable);
                    if (_antigravityPathChecks.TryGetValue(instance.InstanceId, out var cache) &&
                        cache.Config == config && cache.Path == executable && cache.Modified == file.LastWriteTimeUtc &&
                        cache.Length == file.Length && cache.ValidUntil > DateTimeOffset.UtcNow)
                        version = cache.Version;
                    else
                    {
                        version = await ProbeAntigravityPathAsync(new(executable, [], new Dictionary<string, string>
                        {
                            ["PATH"] = SearchPath
                        }), timeout.Token);
                        if (version is not null)
                            _antigravityPathChecks[instance.InstanceId] = new(config, executable, file.LastWriteTimeUtc, file.Length,
                                version, DateTimeOffset.UtcNow.AddMinutes(2));
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            if (AntigravityVersionIsRestricted(version))
                return Result(ProviderHealth.AntigravityRuntimeIncompatible, AntigravityOldVersion, [version!, executable]);
            return Result(ProviderHealth.InstalledWithUncheckedLogin, credentialLabel is null ? AntigravityUnchecked : AntigravityUncheckedKey,
                credentialLabel is null ? null : [credentialLabel]);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(ProviderHealth.Unverified, "Antigravity 在 90 秒内未响应本地状态检查。");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return Result(ProviderHealth.Unverified, AntigravityHealthFailure);
        }

        ProviderDetection Result(ProviderHealth health, string? detail, IReadOnlyList<string>? values = null)
        {
            var installed = health is ProviderHealth.InstalledWithUncheckedLogin or ProviderHealth.AntigravityRuntimeIncompatible ||
                health == ProviderHealth.Unverified && executable.Length > 0;
            return new(instance with
            {
                IsAvailable = installed,
                IsAuthenticated = false,
                Models = [],
                ModelUpdateRequirements = null,
                ModelUpdateChannel = null,
                NewModelIds = null
            }, health, installed ? executable : "") { Detail = detail, DetailValues = values, Version = version };
        }
    }

    internal static async Task<string?> ProbeAntigravityPathAsync(ProviderLaunch launch, CancellationToken ct)
    {
        // Never pass ACP/profile flags, credentials or arbitrary instance arguments to these two probes.
        launch = launch with
        {
            Arguments = [],
            Environment = new Dictionary<string, string>(launch.Environment) { ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true", ["MISE_OFFLINE"] = "1" }
        };
        var versionResult = await Probe(["--version"]);
        if (versionResult is null) return null;
        var version = AntigravityCliVersion().Match(versionResult.Output.Trim()).Groups[1].Value;
        if (version.Length == 0) return null;
        var helpResult = await Probe(["acp", "--help"]);
        return helpResult is not null || AntigravityVersionIsRestricted(version) ? version : null;

        async Task<CommandResult?> Probe(string[] arguments)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var result = await ProviderProbeProcess.RunAsync(StartInfo(launch, arguments, rpc: true), timeout.Token, 64 * 1024);
                return result.ExitCode == 0 ? new(result.ExitCode, result.Output, result.Error) : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException) { return null; }
        }
    }

    internal static bool AntigravityVersionIsRestricted(string? version)
    {
        if (version is null) return false;
        // Initialize's agentInfo is not normalized by the local --version probe.
        var label = AntigravityCliVersion().Match(version.Trim()).Groups[1].Value;
        return Version.TryParse(label.Split('-', 2)[0], out var value) && value < new Version(1, 5, 1);
    }

    internal static bool AntigravityRequiresSignIn(string errorCode, string message) =>
        errorCode == "-32000" || errorCode == "-32603" && message.StartsWith("No browser is available here", StringComparison.Ordinal);

    [GeneratedRegex(@"^(?:v|agy_acp_server_)?([0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex AntigravityCliVersion();

    [GeneratedRegex(@"^(?:agy|antigravity)(?:\.(?:exe|cmd|bat))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AntigravityExecutableName();
}
