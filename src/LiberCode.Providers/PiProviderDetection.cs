using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    internal const string PiInvalidArgumentsDetail = "Pi 启动参数无效：请勿覆盖会话模式或项目授权、传入提示词，或单独指定 --provider。";
    private const string PiAgentDirectoryIsFile = "Pi 的 --agent-dir 需要配置目录，例如 ~/.pi/agent。使用默认目录时可清空此参数。";
    private const string PiMissingDetail = "Pi CLI（`pi`）未安装或不在 PATH 中。请运行 `npm install -g --ignore-scripts @earendil-works/pi-coding-agent` 安装。";
    private static readonly ModelDescriptor PiDefaultModel = new("default", "Pi default", ProviderDriverKind.Pi, [], "");
    private static readonly string[] PiThinkingLevels = ["off", "minimal", "low", "medium", "high", "xhigh", "max"];
    private static readonly string[] PiThinkingLabels = ["Off", "Minimal", "Low", "Medium", "High", "Extra High", "Max"];
    private sealed record PiProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models, string? Version, string? Detail = null, IReadOnlyList<string>? DetailValues = null);

    private static bool PiArgumentHasValue(string key) => key is
        "--agent-dir" or "--api-key" or "--append-system-prompt" or "--exclude-tools" or "-xt" or "--extension" or "-e" or
        "--model" or "--models" or "--name" or "-n" or "--prompt-template" or "--provider" or "--session-dir" or
        "--skill" or "--system-prompt" or "--theme" or "--thinking" or "--tools" or "-t" or "--tui-mode" or "--use-theme";

    private static bool PiArgumentNoValue(string key) => key is
        "--no-approve" or "-na" or "--no-builtin-tools" or "-nbt" or "--no-context-files" or "-nc" or "--no-extensions" or
        "-ne" or "--no-mcp" or "--no-prompt-templates" or "-np" or "--no-skills" or "-ns" or "--no-themes" or
        "--no-tools" or "-nt" or "--offline" or "--verbose";

    internal static string[]? NormalizePiArguments(IReadOnlyList<string> arguments, out string? agentDirectory)
    {
        agentDirectory = null;
        var args = new List<string>(arguments.Count);
        var provider = false;
        var model = false;
        for (var i = 0; i < arguments.Count; ++i)
        {
            var arg = arguments[i];
            var eq = arg.IndexOf('=');
            var key = eq > 0 ? arg[..eq] : arg;
            // Do not permit auto-approval in unattended work. The live driver uses the same guard.
            if (key is "--" or "--continue" or "-c" or "--export" or "--fork" or "--help" or "-h" or
                "--list-models" or "--mode" or "--no-session" or "--print" or "-p" or "--resume" or "-r" or
                "--session" or "--session-id" or "--version" or "-v" or "--approve" or "-a")
                return null;
            if (PiArgumentHasValue(key))
            {
                if (eq < 0 && i + 1 == arguments.Count) return null;
                var value = eq > 0 ? arg[(eq + 1)..] : arguments[++i];
                if (string.IsNullOrWhiteSpace(value) || (eq < 0 && value.StartsWith('-')))
                    return null;
                args.AddRange([key, value]);
                if (key == "--agent-dir") agentDirectory = value;
                provider |= key == "--provider";
                model |= key == "--model";
            }
            else if (PiArgumentNoValue(arg) || (arg.StartsWith("--", StringComparison.Ordinal) && eq > 0))
                args.Add(arg);
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                args.Add(arg); // extension flag, optionally followed by a non-flag value
                if (i + 1 < arguments.Count && !arguments[i + 1].StartsWith('-') && !arguments[i + 1].StartsWith('@'))
                    args.Add(arguments[++i]);
            }
            else return null;
        }
        return provider && !model ? null : args.ToArray();
    }

    private static string[] PiAgentDirectoryArguments(string? directory) =>
        directory is null ? [] : ["--agent-dir", directory];

    private static bool IsPiTrustOption(string arg) => arg is "--no-approve" or "-na";

    private static ProviderLaunch PiProbeLaunch(ProviderLaunch launch)
    {
        var environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" };
        return launch with { Arguments = [], Environment = environment };
    }

    private static string[] PiProbeArgs(string[] args, bool declineTrust) =>
        ["--mode", "rpc", "--no-session", ..args, ..(args.Contains("--offline") ? Array.Empty<string>() : ["--offline"]),
            ..(declineTrust && !args.Any(IsPiTrustOption) ? new[] { "--no-approve" } : [])];

    private async Task<PiProbeResult> DetectPiAsync(ProviderLaunch launch, string[] configuredArguments, CancellationToken ct)
    {
        if (NormalizePiArguments(configuredArguments, out var agentDirectory) is not { } args)
            return new(ProviderHealth.Misconfigured, [], null, PiInvalidArgumentsDetail);

        // Pi can invoke project extensions on session_start. Do not probe from the user's home or a project.
        var cwd = launch.Remote is null ? Path.Combine(dataDirectory, "provider-probe", "pi") : null;
        if (cwd is not null) Directory.CreateDirectory(cwd);
        launch = PiProbeLaunch(launch);
        string version;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var output = await RunAsync(launch, ["--version"], timeout.Token, cwd);
                if (output.ExitCode == 127 && launch.Remote is not null)
                    return new(ProviderHealth.Missing, [], null, PiMissingDetail);
                if (output.ExitCode != 0)
                    return new(ProviderHealth.Unverified, [], null, "Pi CLI 已安装，但运行失败。");
                version = PiCliVersion().Match(output.Output + "\n" + output.Error).Groups[1].Value;
                if (version.Length == 0)
                    return new(ProviderHealth.Unverified, [], null, "LiberCode 无法确定 Pi 的版本。请更新 Pi 后刷新状态。");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.Timeout);
                return new(ProviderHealth.Unverified, [], null, "Pi CLI 已安装，但运行 `pi --version` 时超时。");
            }
            catch (Exception ex) when (IsPiProbeFailure(ex))
            {
                return new(ProviderHealth.Unverified, [], null, "无法执行 Pi CLI 状态检查。");
            }
        }

        var interactiveDetail = "Pi 可用，但发现模型和命令需要交互输入。实际会话将处理。";
        JsonElement state;
        IReadOnlyList<ModelDescriptor> models;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                (state, models) = await ReadPiModelInventoryAsync(launch, args, cwd, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.Timeout);
                return new(ProviderHealth.ReadyWithUnknownLogin, [PiDefaultModel], version, interactiveDetail);
            }
            catch (Exception ex) when (IsPiProbeFailure(ex))
            {
                return new(ProviderHealth.ReadyWithUnknownLogin, [PiDefaultModel], version,
                    "Pi 可用，但 LiberCode 无法刷新其模型和命令。实际会话将重试启动。");
            }
        }

        if (models.Count == 0)
            return new(ProviderHealth.SignedOut, [], version, "Pi 没有可用模型。请在终端中运行 `pi` 并使用 /login，或在 ~/.pi/agent 中配置 API 密钥。");

        var active = Field(state, "model");
        var provider = Text(active, "provider");
        var id = Text(active, "id");
        if (PiNeedsDefaultModelDiagnostic(provider, id, models))
            return new(ProviderHealth.Ready, [PiDefaultModel, ..models], version,
                await DescribePiDefaultAsync(launch, args, agentDirectory, provider, cwd, ct), [provider + "/" + id, provider]);
        return new(ProviderHealth.Ready, [PiDefaultModel, ..models], version);
    }

    private static async Task<(JsonElement State, IReadOnlyList<ModelDescriptor> Models)> ReadPiModelInventoryAsync(
        ProviderLaunch launch, string[] args, string? cwd, CancellationToken ct)
    {
        var declineTrust = launch.Remote is not null;
        try { return await ReadAsync(declineTrust); }
        catch (EndOfStreamException) when (!declineTrust && !args.Any(IsPiTrustOption)) { return await ReadAsync(true); }

        async Task<(JsonElement, IReadOnlyList<ModelDescriptor>)> ReadAsync(bool decline)
        {
            using var rpc = new RpcProcess(launch, PiProbeArgs(args, decline), ct, cwd, discardError: true);
            var state = await RequestPiProbeAsync(rpc, "get_state", ct);
            var data = await RequestPiProbeAsync(rpc, "get_available_models", ct);
            return (state, ParsePiModels(data, state));
        }
    }

    private static async Task<JsonElement> ReadPiWorkspaceCommandsAsync(ProviderLaunch launch, string[] args,
        string directory, CancellationToken ct)
    {
        var declineTrust = launch.Remote is not null;
        try { return await ReadAsync(declineTrust); }
        catch (EndOfStreamException) when (!declineTrust && !args.Any(IsPiTrustOption)) { return await ReadAsync(true); }

        async Task<JsonElement> ReadAsync(bool decline)
        {
            using var rpc = new RpcProcess(launch, PiProbeArgs(args, decline), ct, directory, discardError: true);
            return await RequestPiProbeAsync(rpc, "get_commands", ct);
        }
    }

    private static async Task<JsonElement> RequestPiProbeAsync(RpcProcess rpc, string operation, CancellationToken ct)
    {
        JsonElement frame;
        try { frame = await rpc.RequestAsync("\"type\":\"" + operation + "\"", true, ct); }
        catch (IOException ex) when (ex is not ProviderStartupOutputLimitException && rpc.HasExited)
        {
            throw new EndOfStreamException("Pi exited before answering discovery.", ex);
        }
        if (frame.ValueKind == JsonValueKind.Undefined) throw new EndOfStreamException();
        if (Text(frame, "type") != "response" || Text(frame, "command") != operation ||
            Field(frame, "success").ValueKind != JsonValueKind.True || Field(frame, "data").ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Pi returned an invalid discovery response.");
        return Field(frame, "data");
    }

    internal static IReadOnlyList<ModelDescriptor> ParsePiModels(JsonElement data, JsonElement state)
    {
        if (Field(data, "models") is not { ValueKind: JsonValueKind.Array } array)
            throw new InvalidDataException("Invalid Pi model inventory.");
        var active = Field(state, "model");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var models = new List<ModelDescriptor>();
        foreach (var entry in array.EnumerateArray())
        {
            var provider = Text(entry, "provider");
            var id = Text(entry, "id");
            if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(id))
                throw new InvalidDataException("Invalid Pi model identity.");
            var slug = provider + "/" + id;
            if (!seen.Add(slug)) continue;
            var map = Field(entry, "thinkingLevelMap");
            var choices = Field(entry, "reasoning").ValueKind == JsonValueKind.True
                ? PiThinkingLevels.Select((level, index) => (level, index))
                    .Where(choice => Field(map, choice.level).ValueKind != JsonValueKind.Null &&
                        (choice.index < 5 || Field(map, choice.level).ValueKind != JsonValueKind.Undefined))
                    .Select(choice => new ModelEffortOption(choice.level, PiThinkingLabels[choice.index])).ToArray()
                : [];
            var defaultEffort = "";
            if (provider == Text(active, "provider") && id == Text(active, "id") &&
                Array.IndexOf(PiThinkingLevels, Text(state, "thinkingLevel")) is >= 0 and var at && choices.Length > 0)
                defaultEffort = (choices.FirstOrDefault(choice => Array.IndexOf(PiThinkingLevels, choice.Id) >= at) ?? choices[^1]).Id;
            var imageInput = Field(entry, "input");
            models.Add(new(slug, Text(entry, "name") is { Length: > 0 } name ? name : slug, ProviderDriverKind.Pi,
                choices.Select(choice => choice.Id).ToArray(), defaultEffort,
                SupportsImageInput: imageInput.ValueKind == JsonValueKind.Array
                    ? imageInput.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "image") : null,
                SubProvider: provider, EffortOptions: choices));
        }
        return models;
    }

    internal static bool PiNeedsDefaultModelDiagnostic(string provider, string modelId, IReadOnlyList<ModelDescriptor> models) =>
        IsPiDisplayIdentity(provider) && IsPiDisplayIdentity(modelId) && !models.Any(model => model.SubProvider == provider);

    internal static string PiDefaultModelDiagnostic(string? reason) => reason == "credentials_not_configured"
        ? "Pi 默认模型（{0}）未配置 {1} 的凭据。请选择其他模型，或在终端中运行 `pi` 并使用 /login，或配置该提供方的 API 密钥。"
        : "Pi 默认模型（{0}）使用 {1}，但 Pi 中没有该提供方的可用模型。请选择其他模型，或检查该提供方的配置和 Pi 启动参数。";

    private static bool IsPiDisplayIdentity(string value) =>
        value.Length <= 256 && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    private static async Task<string> DescribePiDefaultAsync(ProviderLaunch launch, string[] args, string? agentDirectory, string provider,
        string? cwd, CancellationToken ct)
    {
        var fallback = PiDefaultModelDiagnostic(null);
        if (args.Contains("--api-key") || provider.StartsWith('-') || provider.Any(char.IsControl))
            return fallback;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var check = await RunAsync(launch, ["auth", "check", "--provider", provider, "--json", "--no-refresh",
                ..PiAgentDirectoryArguments(agentDirectory)], timeout.Token, cwd);
            return PiDefaultModelDiagnostic(Text(Json(check.Output), "reason"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return fallback; }
        catch (Exception ex) when (IsPiProbeFailure(ex)) { return fallback; }
    }

    private static bool IsPiProbeFailure(Exception ex) =>
        ex is IOException or InvalidDataException or Win32Exception or JsonException or InvalidOperationException or UnauthorizedAccessException;

    [GeneratedRegex(@"\bv?([0-9]+\.[0-9]+\.[0-9]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PiCliVersion();
}
