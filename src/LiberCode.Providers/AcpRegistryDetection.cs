using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string AcpRegistryTestSessionFailed = "ACP 智能体无法创建测试会话。";
    private const string AcpRegistryTestSessionTimedOut = "ACP 智能体未在 60 秒内创建测试会话。智能体启动可能较慢，下次刷新提供方时会重试。";
    private const string AcpRegistryAuthenticationFailed = "ACP 智能体无法完成身份验证。";
    private const string AcpRegistryLocalMissing = "此环境的 PATH 中没有可用的本地 ACP 可执行文件。";

    private sealed record AcpRegistryProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        IReadOnlyList<ProviderAuthMethod> Methods, string? Version = null, string? Detail = null,
        IReadOnlyList<string>? DetailValues = null);

    private static async Task<AcpRegistryProbeResult> DetectAcpRegistryV1Async(ProviderLaunch launch, string selectedAuthMethod,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
        using var rpc = new RpcProcess(launch, [], ct, discardError: true);
        var bootstrap = await rpc.RequestAsync(AcpClientDriver.BuildInitializeBody(1, terminalAuth: true), false, ct);
        var bootstrapError = Field(bootstrap, "error");
        if (IsAuthenticationFailure(bootstrapError))
            return new(ProviderHealth.SignedOut, [], [], Detail: AcpRegistryAuthenticationFailed);
        var initialized = Field(bootstrap, "result");
        switch (AcpClientDriver.ReadInitializeContract(initialized))
        {
            case AcpInitializeContract.UnsupportedVersion:
                return new(ProviderHealth.AcpProtocolIncompatible, [], []);
            case AcpInitializeContract.Malformed:
                return new(ProviderHealth.Unverified, [], [], Detail: AcpRegistryTestSessionFailed);
        }

        var methods = ReadAcpAuthMethods(initialized);
        var agentVersion = Text(Field(initialized, "agentInfo"), "version").Trim();
        string? version = agentVersion is { Length: > 0 and <= 100 } && !agentVersion.Any(char.IsControl)
            ? agentVersion : null;
        var updates = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var sessionId = "";
        var canDelete = Field(Field(Field(initialized, "agentCapabilities"), "sessionCapabilities"), "delete");
        try
        {
            var cwd = launch.Remote?.Directory ?? UserHome;
            var reply = await rpc.RequestAsync(AcpClientDriver.BuildSessionNewBody(cwd, AcpInitializeContract.V1), false, ct, Observe);
            var error = Field(reply, "error");
            if (IsAuthenticationFailure(error))
            {
                var method = methods.FirstOrDefault(method => method.Id == selectedAuthMethod) ?? methods.FirstOrDefault();
                var label = method?.Label;
                if (label is not { Length: > 0 and <= 160 } || label.Any(char.IsControl) || method?.Type == "env_var")
                    return new(ProviderHealth.SignedOut, [], methods, version, AcpRegistryAuthenticationFailed);
                return new(ProviderHealth.SignedOut, [], methods, version, method?.Type == "terminal"
                    ? "请在提供方设置中使用“{0}”登录。登录终端将在此环境运行。"
                    : "请在提供方设置中使用“{0}”登录。", [label]);
            }
            var session = Field(reply, "result");
            sessionId = Text(session, "sessionId");
            if (!AcpClientDriver.IsValidSessionSetup(session, AcpInitializeContract.V1))
                return new(ProviderHealth.Unverified, [], methods, version, AcpRegistryTestSessionFailed);

            // Some agents emit complete replacement options after session/new. Wait only while
            // the catalog is incomplete, using the same grace as T3 and ignoring foreign sessions.
            updates.TryGetValue(sessionId, out var liveConfiguration);
            var inventory = ReadInventory(session, liveConfiguration);
            if (inventory.Count <= 1)
            {
                using var grace = CancellationTokenSource.CreateLinkedTokenSource(ct);
                grace.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    while (await rpc.ReadBoundedLineAsync(grace.Token) is { } line)
                    {
                        Observe(Json(line));
                        if (!updates.TryGetValue(sessionId, out liveConfiguration)) continue;
                        inventory = ReadInventory(session, liveConfiguration);
                        if (inventory.Count > 1) break;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }

            // A test session does not establish real authentication even when models are returned.
            return new(ProviderHealth.ReadyWithUnknownLogin,
                inventory.Count > 0 ? inventory : [Model(ProviderDriverKind.AcpRegistry, "default", "Default")],
                methods, version);
        }
        finally
        {
            if ((canDelete.ValueKind is JsonValueKind.Object or JsonValueKind.True) &&
                IsBoundedProbeSessionId(sessionId))
            {
                // The only deletable id comes from this dedicated connection's session/new reply.
                // Use a fresh bounded token so canceling discovery does not leave this empty session behind.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"session/delete\",\"params\":{\"sessionId\":" +
                        Quote(sessionId) + "}", false, cleanup.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException or
                                              JsonException or Win32Exception) { }
            }
        }

        void Observe(JsonElement message)
        {
            if (Text(message, "method") != "session/update") return;
            var parameters = Field(message, "params");
            var id = Text(parameters, "sessionId");
            if (!IsBoundedProbeSessionId(id) || sessionId.Length > 0 && id != sessionId) return;
            var update = Field(parameters, "update");
            if (Text(update, "sessionUpdate") != "config_option_update" ||
                Field(update, "configOptions").ValueKind != JsonValueKind.Array) return;
            if (updates.Count < 4 || updates.ContainsKey(id) || id == sessionId)
                updates[id] = update.Clone();
        }
    }

    private static IReadOnlyList<ModelDescriptor> ReadInventory(JsonElement session, JsonElement liveConfiguration)
    {
        const ProviderDriverKind driver = ProviderDriverKind.AcpRegistry;
        var config = liveConfiguration.ValueKind == JsonValueKind.Object ? liveConfiguration : session;
        var selected = AcpClientDriver.FindSessionConfig(config, "model");
        var native = Field(session, "models");
        var available = selected.ValueKind == JsonValueKind.Object
            ? AcpClientDriver.EnumerateConfigChoices(selected)
                .Select(item => Model(driver, Text(item, "value"), Text(item, "name")))
            : Models(Field(native, "availableModels"), driver, item => Text(item, "modelId"), "name");
        var active = selected.ValueKind == JsonValueKind.Object ? Text(selected, "currentValue") : Text(native, "currentModelId");
        return available.Where(model => model.Id.Length > 0).DistinctBy(model => model.Id)
            .Select(model => model.Id == active ? WithAcpModelOptions(model, config) : model).ToArray();
    }

    private static bool IsBoundedProbeSessionId(string value) =>
        value.Length is > 0 and <= 128 && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    private static bool IsAuthenticationFailure(JsonElement error) =>
        Field(error, "code").ToString() == "-32000" || AcpRegistryAuthFailure().IsMatch(Text(error, "message"));

    [GeneratedRegex(@"\b(?:authenticat(?:e|ed|es|ing|ion)|credentials?|log(?:[\s-]+)?in)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AcpRegistryAuthFailure();
}
