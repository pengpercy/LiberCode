using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string FxMissing = "fx 未安装或不在 PATH 中。";
    private static readonly (string Id, string Name)[] FxBuiltInBackends =
        [("gateway", "Vercel AI Gateway"), ("codex", "Codex subscription"), ("grok", "Grok subscription")];
    private static readonly ModelEffortOption[] FxEfforts =
        [new("auto", "Auto"), new("low", "Low"), new("medium", "Medium"), new("high", "High"), new("xhigh", "Extra High"), new("max", "Max")];
    internal sealed record FxProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models, string? Version,
        string? Detail = null, IReadOnlyList<string>? DetailValues = null);

    private static async Task<FxProbeResult> DetectFxAsync(ProviderLaunch launch, CancellationToken ct)
    {
        launch = launch with
        {
            Arguments = [],
            Environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" }
        };
        var versionInfo = await RunAsyncWithBudget(launch, ["--version"], ct);
        if (versionInfo is null) return new(ProviderHealth.Unverified, [], null, "无法运行 `fx --version`。");
        if (versionInfo.ExitCode != 0) return new(ProviderHealth.Unverified, [], null, "fx 已安装，但运行失败。");
        string? version = PiCliVersion().Match(versionInfo.Output + "\n" + versionInfo.Error).Groups[1].Value;
        if (version.Length == 0) version = null;
        var status = await ReadAsync(launch, ["status", "--json"], ct);
        var configured = launch.Remote is null ? await ReadFxConfiguredBackendsAsync(launch, ct) : [];
        var backends = await Task.WhenAll(FxBuiltInBackends.Concat(configured.Select(id => (Id: id, Name: id))).Select(async backend =>
        {
            var scoped = launch with { Environment = new Dictionary<string, string>(launch.Environment)
            {
                ["FX_PROVIDER"] = backend.Id, ["FX_MODEL"] = "default"
            }};
            var auth = ReadFxAuthentication(await ReadAsync(scoped, ["status", "--json"], ct));
            IReadOnlyList<string>? ids = null;
            if (auth is not false && Field(await ReadAsync(scoped, ["models", "--json"], ct), "ids") is { ValueKind: JsonValueKind.Array } array &&
                array.EnumerateArray().All(entry => entry.ValueKind == JsonValueKind.String))
                ids = array.EnumerateArray().Select(entry => entry.GetString()!.Trim())
                    .Where(id => id.Length > 0 && !id.Any(char.IsControl)).Distinct(StringComparer.Ordinal).ToArray();
            return (backend.Id, backend.Name, Auth: auth, Ids: ids);
        }));
        ct.ThrowIfCancellationRequested();

        return ProjectFxStatus(status, backends, version);

        static async Task<JsonElement> ReadAsync(ProviderLaunch executable, string[] args, CancellationToken token)
        {
            var output = await RunAsyncWithBudget(executable, args, token);
            return output?.ExitCode == 0 ? Json(output.Output) : default;
        }

        static async Task<CommandResult?> RunAsyncWithBudget(ProviderLaunch executable, string[] args, CancellationToken token)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(10));
            try { return await RunAsync(executable, args, budget.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            catch (ProviderStartupOutputLimitException) { throw; }
            catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException) { return null; }
        }
    }

    internal static FxProbeResult ProjectFxStatus(JsonElement status,
        IReadOnlyList<(string Id, string Name, bool? Auth, IReadOnlyList<string>? Ids)> backends, string? version)
    {
        var authDefault = ReadFxAuthentication(status);
        if (authDefault != true && backends.All(backend => backend.Auth != true))
            return authDefault == false
                ? new(ProviderHealth.SignedOut, [], version, "请运行 `fx login` 登录。")
                : new(ProviderHealth.Unverified, [], version, "fx 已安装，但无法确定登录状态。");

        var source = Text(status, "model_source").Trim();
        var defaultBackend = backends.FirstOrDefault(backend =>
            source.Length == 0 ? backend.Id == "gateway" : backend.Id == source || backend.Name == source);
        var defaultModel = Text(status, "model").Trim();
        var models = new List<ModelDescriptor> { FxModel("default", defaultModel.Length == 0 ? "Default" : $"Default ({defaultModel})", null) };
        models.AddRange(backends.SelectMany(backend => (backend.Ids ?? []).Select(id => FxModel(backend.Id + ":" + id, id, backend.Name))));
        if (defaultBackend.Auth == false)
            return new(ProviderHealth.Ready, models, version, "fx 的默认后端 {0} 未登录。请选择其他后端的模型，或登录。", [defaultBackend.Name]);
        if (!backends.Any(backend => backend.Auth != false) || backends.Any(backend => backend.Auth != false && backend.Ids is null))
            return new(ProviderHealth.Ready, models, version, "fx 已安装，但无法列出所有模型。模型选项可能不完整。");
        return new(ProviderHealth.Ready, models, version);
    }

    private static bool? ReadFxAuthentication(JsonElement data) => Text(data, "auth").Trim() switch
    {
        "" => null,
        "missing" => false,
        _ => true
    };

    private static ModelDescriptor FxModel(string id, string label, string? backend) =>
        new(id, label, ProviderDriverKind.Fx, FxEfforts.Select(option => option.Id).ToArray(), "medium", SubProvider: backend, EffortOptions: FxEfforts);

    private static async Task<string[]> ReadFxConfiguredBackendsAsync(ProviderLaunch launch, CancellationToken ct)
    {
        var home = (launch.Environment.GetValueOrDefault("FX_HOME") ?? Environment.GetEnvironmentVariable("FX_HOME"))?.Trim();
        try
        {
            var path = Path.Combine(string.IsNullOrEmpty(home) ? Path.Combine(UserHome, ".fx") : home, "settings.json");
            await using var stream = File.OpenRead(path);
            if (stream.Length > 1024 * 1024) return [];
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var providers = Field(document.RootElement, "providers");
            return providers.ValueKind != JsonValueKind.Object ? [] : providers.EnumerateObject()
                .Select(entry => entry.Name).Where(id => FxBackendId().IsMatch(id) &&
                    !FxBuiltInBackends.Any(builtIn => builtIn.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).Take(24).ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FxBackendId();
}
