using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string MuseMissingDetail = "未找到 Muse Code CLI（`muse`）。请在此设备上安装 Muse Code 并运行 `muse login`。";
    private const string MuseVersionFailure = "无法执行 Muse Code CLI。请检查此设备上的可执行文件路径。";
    private const string MuseVersionTimeout = "Muse Code CLI 版本检查超时。";
    private const string MuseIncomplete = "Muse Code 尚未安装完成。请在此设备上运行 `muse --version`，然后刷新状态。";
    private const string MuseRunFailure = "Muse Code CLI 已安装，但运行失败。";
    private const string MuseCatalogFailure = "Muse Code SDK 无法读取模型目录。请检查 Muse 安装，并在此设备上运行 `muse login`。";
    private const string MuseEmpty = "Muse Code 未返回模型。请在此设备上运行 `muse login`，然后刷新状态。";

    private static readonly string[] MuseFallbackEffort = ["low", "medium", "high", "xhigh", "max"];
    private static readonly IReadOnlyDictionary<string, string> MuseEffortLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["none"] = "None", ["minimal"] = "Minimal", ["low"] = "Low", ["medium"] = "Medium",
        ["high"] = "High", ["xhigh"] = "Extra High", ["max"] = "Max", ["ultra"] = "Ultra",
    };

    private sealed record MuseProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        string? Version = null, string? Detail = null);

    private async Task<MuseProbeResult> DetectMuseAsync(ProviderLaunch launch, CancellationToken ct)
    {
        // Keep native MSP read-only and prevent a status refresh from installing a missing mise tool.
        launch = PrepareMuseLaunch(launch);
        launch = launch with
        {
            Environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" }
        };
        string? version;
        using (var versionDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            versionDeadline.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                var result = await RunAsync(launch, ["--version"], versionDeadline.Token);
                if (result.ExitCode != 0)
                    return new(ProviderHealth.Unverified, [], Detail: result.Error.Contains("installed binary is missing", StringComparison.Ordinal)
                        ? MuseIncomplete : MuseRunFailure);
                version = ParseMuseCliVersion(result.Output + "\n" + result.Error);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.Timeout);
                return new(ProviderHealth.Unverified, [], Detail: MuseVersionTimeout);
            }
            catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                return new(ProviderHealth.Unverified, [], Detail: MuseVersionFailure);
            }
        }

        // Muse's catalog budget is the 8s startup deadline plus 4s to read the models.
        using var catalogDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        catalogDeadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var token = catalogDeadline.Token;
            using var rpc = new RpcProcess(launch, ["serve", "--disable-shell", "--disable-write", "--no-session-log"], token, discardError: true);
            using (var startupDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                startupDeadline.CancelAfter(TimeSpan.FromSeconds(8));
                var init = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"libercode\",\"title\":\"LiberCode\",\"version\":\"1\"},\"capabilities\":{\"requestedCapabilities\":[]}}", false, startupDeadline.Token);
                if (Field(init, "result").ValueKind != JsonValueKind.Object)
                    return new(ProviderHealth.ModelCatalogUnavailable, [], version, MuseCatalogFailure);
                await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}", startupDeadline.Token);
            }

            var result = Field(await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"model/list\",\"params\":{}", false, token), "result");
            var models = ParseMuseModelCatalog(result);
            if (models is null)
                return new(ProviderHealth.ModelCatalogUnavailable, [], version, MuseCatalogFailure);
            // MSP may serve a cached catalog while signed out; a nonempty response never proves login.
            return new(ProviderHealth.ReadyWithUnknownLogin, models, version, models.Count == 0 ? MuseEmpty : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.Timeout);
            return new(ProviderHealth.ModelCatalogUnavailable, [], version, MuseCatalogFailure);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException or JsonException)
        {
            return new(ProviderHealth.ModelCatalogUnavailable, [], version, MuseCatalogFailure);
        }
    }

    internal static IReadOnlyList<ModelDescriptor>? ParseMuseModelCatalog(JsonElement result)
    {
        var models = Field(result, "models");
        if (Text(result, "providerId") != "meta" || models.ValueKind != JsonValueKind.Array) return null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var discovered = new List<(ModelDescriptor Model, bool IsDefault)>();
        foreach (var entry in models.EnumerateArray())
        {
            var id = Text(entry, "modelId");
            var label = Field(entry, "displayLabel");
            var provider = Field(entry, "providerId");
            var isDefault = Field(entry, "isDefault");
            var variants = Field(entry, "variants");
            var defaultEffort = Field(entry, "defaultReasoningEffort");
            var tierDescriptions = Field(entry, "reasoningEffortVariants");
            if (id.Length == 0 || label.ValueKind != JsonValueKind.String || provider.ValueKind != JsonValueKind.String ||
                isDefault.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                variants.ValueKind != JsonValueKind.Undefined &&
                    !(variants.ValueKind == JsonValueKind.String && variants.GetString() == "unknown") &&
                    !(variants.ValueKind == JsonValueKind.Array && variants.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String)) ||
                defaultEffort.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String) ||
                tierDescriptions.ValueKind != JsonValueKind.Undefined &&
                    !(tierDescriptions.ValueKind == JsonValueKind.Array && tierDescriptions.EnumerateArray().All(item =>
                        Field(item, "tier").ValueKind == JsonValueKind.String &&
                        Field(item, "description").ValueKind is (JsonValueKind.Undefined or JsonValueKind.String))))
                return null;
            if (provider.GetString() != "meta" || !seen.Add(id)) continue;

            var name = label.GetString()!.Trim();
            if (name.Length == 0) name = id;
            if (name == id && name.StartsWith("muse-", StringComparison.Ordinal))
                name = MuseLowercaseWordStart().Replace(name.Replace('-', ' '), match => match.Value.ToUpperInvariant());
            discovered.Add((WithMuseEffort(Model(ProviderDriverKind.Muse, id, name), entry), isDefault.GetBoolean()));
        }
        // The desktop uses the first descriptor for a new session. Put the native default before other choices.
        return discovered.OrderByDescending(item => item.IsDefault).Select(item => item.Model).ToArray();
    }

    private static ModelDescriptor WithMuseEffort(ModelDescriptor model, JsonElement entry)
    {
        var variants = Field(entry, "variants");
        var reported = variants.ValueKind == JsonValueKind.Array;
        var levels = reported
            ? variants.EnumerateArray().Select(item => item.GetString()!).Where(MuseEffortLabels.ContainsKey).ToArray()
            : MuseFallbackEffort;
        var expected = reported ? Text(entry, "defaultReasoningEffort") : "high";
        var defaultEffort = levels.Contains(expected) ? expected : levels.FirstOrDefault() ?? "";
        var details = Field(entry, "reasoningEffortVariants");
        return model with
        {
            EffortLevels = levels,
            DefaultEffort = defaultEffort,
            EffortOptions = levels.Select(level => new ModelEffortOption(level, MuseEffortLabels[level],
                details.ValueKind == JsonValueKind.Array
                    ? Text(details.EnumerateArray().FirstOrDefault(item => Text(item, "tier") == level), "description")
                    : "")).ToArray()
        };
    }

    internal static string? ResolveMuseReasoningEffort(ModelDescriptor? model, string? requested)
    {
        if (model is null) return requested is not null && MuseEffortLabels.ContainsKey(requested) ? requested : null;
        if (requested is not null && model.EffortLevels.Contains(requested, StringComparer.Ordinal) &&
            MuseEffortLabels.ContainsKey(requested)) return requested;
        if (model.EffortLevels.Contains(model.DefaultEffort, StringComparer.Ordinal) &&
            MuseEffortLabels.ContainsKey(model.DefaultEffort)) return model.DefaultEffort;
        return model.EffortLevels.FirstOrDefault(MuseEffortLabels.ContainsKey);
    }

    internal static string? ParseMuseCliVersion(string value)
    {
        var release = MuseReleaseVersion().Match(value);
        if (release.Success) return release.Value;
        var generic = MuseGenericVersion().Match(value);
        return generic.Success ? generic.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\b\d+\.\d+\.\d+-R\d+(?:\.\d+)?\b")]
    private static partial Regex MuseReleaseVersion();

    [GeneratedRegex(@"\bv?(\d+\.\d+\.\d+)\b")]
    private static partial Regex MuseGenericVersion();

    [GeneratedRegex(@"\b[a-z]")]
    private static partial Regex MuseLowercaseWordStart();
}
