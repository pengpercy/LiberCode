using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Net;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string OpenCodeCliMissing = "未安装 OpenCode CLI（`opencode`），或它不在 PATH 上。";
    private const string OpenCodeAuthRejected = "OpenCode 服务器拒绝了身份验证。请检查服务器 URL 和密码。";
    private const string OpenCodeConnectionFailed = "无法连接到配置的 OpenCode 服务器。";
    private const string OpenCodeV2CatalogUnavailable = "已识别 OpenCode 2.x 服务器，但此连接暂不支持读取 2.x 模型目录。";
    private const string OpenCodeServerNoProviders = "已连接到配置的 OpenCode 服务器，但它未报告任何已连接的上游提供方。";
    private const string OpenCodeLocalNoProviders = "OpenCode 可用，但未报告任何已连接的上游提供方。";
    private const string OpenCodeEmptyModels = "OpenCode 上游提供方已连接，但尚未列出任何模型。";
    private const string OpenCodeHealthCheckFailed = "无法执行 OpenCode CLI 状态检查。";
    private const string OpenCodeInventoryFailed = "无法加载 OpenCode 提供方清单。";

    internal sealed record OpenCodeProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        string? Detail = null, string? Version = null);

    private static async Task<OpenCodeProbeResult> DetectLocalOpenCodeAsync(ProviderLaunch launch, CancellationToken ct, CancellationToken callerCancellation)
    {
        // Inventory is an independent CLI preflight; an owned HTTP turn still verifies its own server.
        // An empty stored-credentials list cannot prove sign-out (env and external auth also exist).
        var credentials = await RunAsync(launch, ["auth", "list"], ct);
        if (credentials.ExitCode != 0) return new(ProviderHealth.Unverified, [], OpenCodeHealthCheckFailed);
        if (credentials.Output.Contains("0 credentials", StringComparison.OrdinalIgnoreCase) ||
            credentials.Error.Contains("0 credentials", StringComparison.OrdinalIgnoreCase))
            return new(ProviderHealth.ModelCatalogUnavailable, [], OpenCodeLocalNoProviders);
        var list = await RunAsync(launch, ["models"], ct);
        if (list.ExitCode != 0) return new(ProviderHealth.Unverified, [], OpenCodeInventoryFailed);
        var models = ParseModelLines(list.Output, ProviderDriverKind.OpenCode, id => id.Count(ch => ch == '/') == 1);
        if (models.Count == 0) return new(ProviderHealth.ModelCatalogUnavailable, [], OpenCodeEmptyModels);

        // Remote detection also shares this inventory path. Never add an SSH invocation
        // for optional version metadata.
        if (launch.Remote is not null) return new(ProviderHealth.Ready, models);

        // Optional metadata must not demote an already healthy model catalog.
        string? version = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            if (!deadline.IsCancellationRequested)
            {
                var result = await ProviderProbeProcess.RunAsync(StartInfo(launch, ["--version"]), deadline.Token, maxCharacters: 4096);
                if (result.ExitCode == 0 && !deadline.IsCancellationRequested)
                    version = ClassifyLocalOpenCodeVersion(result.Output)?.Version;
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !callerCancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException) { }
        callerCancellation.ThrowIfCancellationRequested();
        return new(ProviderHealth.Ready, models, Version: version);
    }

    internal static (string Generation, string Version)? ClassifyLocalOpenCodeVersion(string output)
    {
        if (output.Length > 4096) return null;
        var match = OpenCodeLocalVersion().Match(output);
        if (!match.Success || !int.TryParse(match.Groups["major"].ValueSpan,
            NumberStyles.None, CultureInfo.InvariantCulture, out var major)) return null;
        return (major >= 2 ? "v2" : "v1", match.Groups["version"].Value);
    }

    [GeneratedRegex(@"\bv?(?<version>(?<major>[0-9]{1,9})\.[0-9]{1,9}\.[0-9]{1,9})\b",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript)]
    private static partial Regex OpenCodeLocalVersion();

    internal static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> ReadOpenCodeServerAsync(Uri url, string password,
        CancellationToken ct, HttpClient? client = null)
    {
        var result = await ReadOpenCodeServerProbeAsync(url, password, ct, client);
        return (result.Health, result.Models);
    }

    internal static async Task<OpenCodeProbeResult> ReadOpenCodeServerProbeAsync(Uri url, string password,
        CancellationToken ct, HttpClient? client = null)
    {
        client ??= OpenCodeClient;
        ct.ThrowIfCancellationRequested();
        string? healthyVersion = null;
        OpenCodeProbeResult Result(ProviderHealth health, string detail) => new(health, [], detail, healthyVersion);
        try
        {
            using (var healthDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                healthDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                using (var infoRequest = OpenCodeProbeRequest(url, "/api/info", password))
                using (var info = await client.SendAsync(infoRequest, HttpCompletionOption.ResponseHeadersRead, healthDeadline.Token))
                {
                    if (IsOpenCodeAuthRejection(info.StatusCode))
                        return Result(ProviderHealth.SignedOut, OpenCodeAuthRejected);

                    if (info.StatusCode == HttpStatusCode.OK &&
                        string.Equals(info.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using var infoJson = await ReadOpenCodeProbeJsonAsync(info, 16 * 1024, healthDeadline.Token);
                            if (infoJson is not null && TryReadOpenCodeV2InfoVersion(infoJson.RootElement) is { } version)
                            {
                                // The 2.x catalog does not have the v1 /provider schema.
                                healthyVersion = version;
                                return Result(ProviderHealth.ModelCatalogUnavailable, OpenCodeV2CatalogUnavailable);
                            }
                        }
                        catch (JsonException)
                        {
                            // An unrecognized optional info response cannot identify this server.
                        }
                    }
                }
                using var healthRequest = OpenCodeProbeRequest(url, "/global/health", password);
                using var health = await client.SendAsync(healthRequest, HttpCompletionOption.ResponseHeadersRead, healthDeadline.Token);
                if (IsOpenCodeAuthRejection(health.StatusCode))
                    return Result(ProviderHealth.SignedOut, OpenCodeAuthRejected);

                // For installations or reverse proxies exposing only /provider, explicit
                // missing/unsupported route responses can use the original compatibility path.
                if (health.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed))
                {
                    if (!health.IsSuccessStatusCode) return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
                    using var healthJson = await ReadOpenCodeProbeJsonAsync(health, 16 * 1024, healthDeadline.Token);
                    var version = healthJson is null ? "" : Text(healthJson.RootElement, "version").Trim();
                    if (healthJson is null || Field(healthJson.RootElement, "healthy").ValueKind != JsonValueKind.True ||
                        version.Length is 0 or > 128 || !OpenCodeServerVersion().IsMatch(version))
                        return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
                    healthyVersion = version;
                }
            }

            using var catalogDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            catalogDeadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = OpenCodeProbeRequest(url, "/provider", password);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, catalogDeadline.Token);
            if (IsOpenCodeAuthRejection(response.StatusCode)) return Result(ProviderHealth.SignedOut, OpenCodeAuthRejected);
            if (!response.IsSuccessStatusCode) return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
            using var json = await ReadOpenCodeProbeJsonAsync(response, 8 * 1024 * 1024, catalogDeadline.Token);
            if (json is null) return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
            var connectedProviders = Field(json.RootElement, "connected");
            if (connectedProviders.ValueKind != JsonValueKind.Array ||
                connectedProviders.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
            if (Field(json.RootElement, "all") is not { ValueKind: JsonValueKind.Array } providers)
                return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
            var connected = StringArray(connectedProviders, item => item.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
            if (connected.Count == 0) return Result(ProviderHealth.ModelCatalogUnavailable, OpenCodeServerNoProviders);
            var inventory = new List<ModelDescriptor>();
            foreach (var provider in providers.EnumerateArray())
            {
                var name = Text(provider, "id");
                if (!connected.Contains(name) || Field(provider, "models") is not { ValueKind: JsonValueKind.Object } models) continue;
                var label = Text(provider, "name").Trim();
                foreach (var entry in models.EnumerateObject())
                {
                    var item = entry.Value;
                    var id = Text(item, "id").Trim();
                    var displayName = Text(item, "name").Trim();
                    if (id.Length == 0 || displayName.Length == 0) continue;
                    inventory.Add(Model(ProviderDriverKind.OpenCode, $"{name}/{id}", displayName) with
                    {
                        SubProvider = label.Length > 0 ? label : null,
                        IsLegacy = Text(item, "status") == "deprecated",
                        SupportsImageInput = Field(Field(item, "modalities"), "input") is { ValueKind: JsonValueKind.Array } modes
                            ? modes.EnumerateArray().Any(mode => mode.ValueKind == JsonValueKind.String && mode.GetString() == "image")
                            : null
                    });
                }
            }
            return inventory.Count > 0
                ? new(ProviderHealth.Ready, inventory.DistinctBy(model => model.Id, StringComparer.Ordinal)
                    .OrderBy(model => model.Label, StringComparer.CurrentCulture).ToArray(), null, healthyVersion)
                : Result(ProviderHealth.ModelCatalogUnavailable, OpenCodeEmptyModels);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
        }
        catch (Exception error) when (error is JsonException or HttpRequestException or IOException)
        {
            return Result(ProviderHealth.Unverified, OpenCodeConnectionFailed);
        }
    }

    private static string? TryReadOpenCodeV2InfoVersion(JsonElement info)
    {
        var pid = Field(info, "pid");
        if (pid.ValueKind != JsonValueKind.Number || !pid.TryGetInt32(out var parsedPid) || parsedPid <= 0)
            return null;
        var version = Text(info, "version").Trim();
        if (version.Length is 0 or > 128 || !OpenCodeServerVersion().IsMatch(version))
            return null;
        var triple = version.TrimStart('v').Split('-', '+')[0];
        return Version.TryParse(triple, out var parsed) && parsed.Build >= 0 && parsed.Major >= 2 ? version : null;
    }

    internal sealed record OpenCodeV2CatalogLabel(string ProviderId, string ModelId, string Name,
        string? ProviderName, bool IsDeprecated);

    // A passive projection of an already decoded catalog. This is not a
    // ModelDescriptor and must not publish a selectable configured 2.x model
    // while the configured-server sender only implements the older protocol.
    internal static IReadOnlyList<OpenCodeV2CatalogLabel> ProjectOpenCodeV2CatalogLabels(
        JsonElement modelsEnvelope, JsonElement providersEnvelope)
    {
        var rows = Field(modelsEnvelope, "data");
        if (rows.ValueKind != JsonValueKind.Array) return [];
        var providerNames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Field(providersEnvelope, "data") is { ValueKind: JsonValueKind.Array } providers)
        {
            foreach (var provider in providers.EnumerateArray().Take(4096))
            {
                var id = CatalogLabel(provider, "id");
                var name = CatalogLabel(provider, "name");
                if (id is not null && name is not null) providerNames.TryAdd(id, name);
            }
        }

        var labels = new List<OpenCodeV2CatalogLabel>();
        var seen = new HashSet<(string Provider, string Model)>();
        foreach (var model in rows.EnumerateArray().Take(4096))
        {
            var providerId = CatalogLabel(model, "providerID");
            var modelId = CatalogLabel(model, "id");
            var name = CatalogLabel(model, "name");
            if (providerId is null || modelId is null || name is null || !seen.Add((providerId, modelId))) continue;
            labels.Add(new(providerId, modelId, name, providerNames.GetValueOrDefault(providerId),
                Text(model, "status") == "deprecated"));
        }
        return labels;
    }

    private static string? CatalogLabel(JsonElement row, string property)
    {
        var value = Text(row, property).Trim();
        return value.Length is > 0 and <= 256 && !value.Any(char.IsControl) ? value : null;
    }

}
