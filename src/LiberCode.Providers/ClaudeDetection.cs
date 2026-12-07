using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private sealed record ClaudeProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        Version? Version = null, string? Detail = null, IReadOnlyList<string>? DetailValues = null);

    private static async Task<ClaudeProbeResult> DetectClaudeAsync(ProviderLaunch launch, bool customEndpoint,
        CancellationToken ct)
    {
        // The upstream machine probe starts the configured CLI with no prompt, and takes
        // auth/model evidence from the same controlled initialize response.
        launch = launch with
        {
            Environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" }
        };
        Version? version;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                var result = await RunAsync(launch, ["--version"], deadline.Token);
                if (result.ExitCode != 0)
                    return new(ProviderHealth.Unverified, [], Detail: "Claude Agent CLI 已安装，但运行失败。");
                var match = ClaudeProbeVersion().Match(result.Output + "\n" + result.Error);
                version = Version.TryParse(match.Groups[1].Value, out var parsed) ? parsed : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new(ProviderHealth.Unverified, [], Detail: "Claude Agent CLI 已安装，但运行失败。运行命令时超时。");
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            {
                return new(ProviderHealth.Unverified, [], Detail: "无法执行 Claude Agent CLI 状态检查。");
            }
        }

        var (probeLaunch, args) = PrepareClaudeModelProbe(launch);
        // T3 retains the known first-party model descriptors when initialization is
        // inconclusive. These labels are not evidence of readiness or usable credentials.
        ClaudeProbeResult Inconclusive(string detail) => new(ProviderHealth.Unverified,
            customEndpoint ? [] : CreateClaudeCatalog(default, version), version, detail);
        using var capabilities = CancellationTokenSource.CreateLinkedTokenSource(ct);
        capabilities.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var token = capabilities.Token;
            using var rpc = new RpcProcess(probeLaunch, args, token, discardError: true);
            await rpc.SendAsync("{\"type\":\"control_request\",\"request_id\":\"models\",\"request\":{\"subtype\":\"initialize\"}}", token);
            while (await rpc.ReadBoundedLineAsync(token) is { } line)
            {
                if (!TryReadClaudeProbeReply(line, "models", out var init, allowLegacyUntypedSuccess: !customEndpoint)) continue;
                if (init.ValueKind != JsonValueKind.Object)
                    return Inconclusive("Claude Agent CLI 在检查账号状态时失败。");
                var settings = version >= new Version(2, 1, 261)
                    ? await ReadClaudeEffortSettingsAsync(rpc, token) : default;
                ct.ThrowIfCancellationRequested();
                if (!customEndpoint && ClaudeInitializationReportsSignedOut(init))
                {
                    var home = launch.Environment.GetValueOrDefault("CLAUDE_CONFIG_DIR");
                    if (string.IsNullOrWhiteSpace(home) && launch.Remote is null &&
                        !launch.RemovedEnvironment.Contains("CLAUDE_CONFIG_DIR"))
                        home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                    return string.IsNullOrWhiteSpace(home) || home.Any(char.IsControl)
                        ? new(ProviderHealth.SignedOut, [], version,
                            "Claude Code 未登录。请在此提供方的设置中登录 Claude Code，或运行 `claude auth login` 后重试。")
                        : new(ProviderHealth.SignedOut, [], version,
                            "Claude 无法进行认证。请在此提供方的设置中登录 Claude Code，或在此环境的设备上从 {0} 运行 `claude auth login`，并将 CLAUDE_CONFIG_DIR 设为 {1}，然后新建会话。若使用 API 密钥认证，请检查该实例配置的凭据。",
                            [Quote(launch.Remote?.Directory ?? UserHome), Quote(home)]);
                }
                // A successful CLI handshake does not verify a custom gateway's credentials.
                var health = customEndpoint ? ProviderHealth.ReadyWithUnknownLogin : ProviderHealth.Ready;
                return new(health, CreateClaudeCatalog(init, version, settings,
                    allowBundledFallback: !customEndpoint), version);
            }
            return Inconclusive("无法从初始化结果确认 Claude 的认证状态。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Inconclusive("检查 Claude 账号状态时超时（25 秒）。");
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        {
            return Inconclusive("Claude Agent CLI 在检查账号状态时失败。");
        }
    }

    internal static bool ClaudeInitializationReportsSignedOut(JsonElement initialization)
    {
        var account = Field(initialization, "account");
        var provider = Text(account, "apiProvider");
        var key = Text(account, "apiKeySource");
        return provider is ("" or "firstParty") && Text(account, "tokenSource") == "none" &&
            key is ("" or "none") && Text(account, "email").Length == 0 && Text(account, "subscriptionType").Length == 0;
    }

    [GeneratedRegex(@"\bv?(\d+\.\d+\.\d+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClaudeProbeVersion();
}
