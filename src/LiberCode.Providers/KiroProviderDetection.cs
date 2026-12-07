using System.ComponentModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string KiroMissingDetail = "Kiro CLI（`kiro-cli`）未安装或不在 PATH 中。";
    private const string KiroVersionFailedDetail = "无法运行 `kiro-cli --version`。";
    private const string KiroVersionExitedDetail = "Kiro CLI 已安装，但运行失败。";
    private const string KiroSignedOutDetail = "Kiro CLI 已安装，但尚未登录。请运行 `kiro-cli login`。";
    private const string KiroAuthUnknownDetail = "无法确认 Kiro 的登录状态。请运行 `kiro-cli whoami` 检查。";

    private sealed record KiroProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        string? Version = null, string? Detail = null);

    private static async Task<KiroProbeResult> DetectKiroAsync(ProviderLaunch launch, CancellationToken ct)
    {
        // These finite probes never use turn arguments or install tools from a version-manager shim.
        launch = launch with
        {
            Arguments = [],
            Environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" }
        };
        var versionResult = await ProbeAsync(["--version"]);
        if (versionResult is null)
            return new(ProviderHealth.Unverified, [], Detail: KiroVersionFailedDetail);
        if (versionResult.ExitCode != 0)
            return new(ProviderHealth.Unverified, [], Detail: KiroVersionExitedDetail);

        var parsed = KiroCliVersion().Match(versionResult.Output + "\n" + versionResult.Error).Groups[1].Value;
        string? version = parsed.Length > 0 ? parsed : null;
        var whoami = await ProbeAsync(["whoami", "--format", "json"]);
        // Upstream reads whoami's exit status, not optional identity metadata, and only the
        // explicit non-zero JSON marker is a sign-out. Its text profile and stderr can vary.
        if (whoami is { ExitCode: not 0 } && whoami.Output.Contains("\"account\":null", StringComparison.Ordinal))
            return new(ProviderHealth.SignedOut, [], version, KiroSignedOutDetail);
        if (whoami is not { ExitCode: 0 })
            return new(ProviderHealth.InstalledWithUncheckedLogin, [], version, KiroAuthUnknownDetail);

        // Running --list-models when signed out may open browser login. From here an optional
        // timeout/incorrect catalog may remove model choices, but cannot undo proven sign-in.
        var listing = await ProbeAsync(["chat", "--list-models", "--format", "json"]);
        return new(ProviderHealth.Ready, ReadKiroCatalog(listing), version);

        async Task<CommandResult?> ProbeAsync(string[] arguments)
        {
            using var step = CancellationTokenSource.CreateLinkedTokenSource(ct);
            step.CancelAfter(TimeSpan.FromSeconds(10));
            try { return await RunAsync(launch, arguments, step.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            {
                return null;
            }
        }
    }

    private static IReadOnlyList<ModelDescriptor> ReadKiroCatalog(CommandResult? listing)
    {
        const ProviderDriverKind driver = ProviderDriverKind.Kiro;
        const string fallbackAlias = "auto";
        var bootstrap = Model(driver, "default", "Kiro default") with { Aliases = [fallbackAlias] };
        if (listing is not { ExitCode: 0 })
            return [bootstrap];

        var catalog = Json(listing.Output.Trim());
        var models = Field(catalog, "models");
        var preferred = Field(catalog, "default_model");
        if (models.ValueKind != JsonValueKind.Array || models.GetArrayLength() == 0 ||
            preferred.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String) ||
            models.EnumerateArray().Any(item => Field(item, "model_id").ValueKind != JsonValueKind.String ||
                Field(item, "model_name").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String)))
            return [bootstrap];

        var defaultId = preferred.ValueKind == JsonValueKind.String ? preferred.GetString()! : fallbackAlias;
        var available = Models(models, driver, item => Text(item, "model_id"), "model_name");
        var defaultModel = available.FirstOrDefault(model => model.Id == defaultId);
        bootstrap = bootstrap with { Label = defaultModel?.Label ?? bootstrap.Label, Aliases = [defaultId] };
        var mapped = available.Where(model => model.Id != "default" || model.Id == defaultId)
            .Select(model => model.Id == defaultId ? bootstrap : model).DistinctBy(model => model.Id).ToArray();
        return defaultModel is null ? [bootstrap, ..mapped] : mapped;
    }

    [GeneratedRegex(@"\bv?([0-9]+\.[0-9]+\.[0-9]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex KiroCliVersion();
}
