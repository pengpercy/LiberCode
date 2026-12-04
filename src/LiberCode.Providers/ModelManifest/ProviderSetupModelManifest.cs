using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static readonly HttpClient ManifestClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false });
    private readonly ProviderModelManifestStore _modelManifest = new(Path.Combine(dataDirectory, "model-manifest.json"), ManifestClient, TimeProvider.System);

    public long ModelManifestRevision => _modelManifest.Revision;
    public ProviderModelManifestStatus ModelManifestStatus => _modelManifest.Status;

    public Task<bool> RefreshModelManifestAsync(bool enabled, bool interactive) =>
        _modelManifest.RefreshAsync(enabled, interactive);

    private static string ModelFamily(ProviderDriverKind driver, string id) =>
        driver == ProviderDriverKind.Codex && id.StartsWith("openai.gpt-", StringComparison.Ordinal) ? id["openai.".Length..] : id;

    private static ProviderManifestModel? FindLiveModel(ProviderDriverKind driver, ModelDescriptor model, IReadOnlyList<ProviderManifestModel> live)
    {
        string Key(string id) => driver == ProviderDriverKind.Claude
            ? FindClaudeCatalogEntry(id)?.Id ?? StripClaudeRouteDecoration(id) : ModelFamily(driver, id);
        var keys = (model.Aliases ?? []).Prepend(model.Id).Select(Key).ToHashSet(StringComparer.Ordinal);
        return live.FirstOrDefault(entry => keys.Contains(entry.Id)) ??
            live.FirstOrDefault(entry => entry.Aliases.Any(keys.Contains));
    }

    internal static IReadOnlyList<ModelDescriptor> ApplyProviderModelManifest(ProviderInstanceInfo instance, Version? version,
        IReadOnlyList<ModelDescriptor> inventory, IReadOnlyList<ProviderManifestModel>? live)
    {
        if (live is null) return inventory;
        var driver = instance.Driver;
        var result = new List<ModelDescriptor>();
        var reported = new Dictionary<string, ModelDescriptor>(StringComparer.Ordinal);
        foreach (var model in inventory)
        {
            var metadata = FindLiveModel(driver, model, live);
            if (metadata is null) result.Add(model);
            else if (driver != ProviderDriverKind.Claude || version is null || metadata.IsCompatible(version))
            {
                var described = model with { Label = metadata.Label, IsLegacy = metadata.Legacy };
                if (driver == ProviderDriverKind.Codex) result.Add(described);
                else reported.TryAdd(metadata.Id, described);
            }
        }
        if (driver != ProviderDriverKind.Claude) return result;
        var firstParty = instance.Configuration?.ServerUrl.Length is null or 0;
        // The feed can refine known fallback entries, but it cannot itself make
        // an unreported model selectable. Gateways rely entirely on discovery.
        return live.Select(entry =>
        {
            if (reported.TryGetValue(entry.Id, out var detected)) return detected;
            if (!firstParty || !entry.Id.StartsWith("claude-", StringComparison.Ordinal) ||
                !entry.Id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-') ||
                version is null || !entry.IsCompatible(version)) return null;
            return FindClaudeCatalogEntry(entry.Id) is { } bundled
                ? DescribeClaudeModel(bundled, entry.Id) with { Label = entry.Label, IsLegacy = entry.Legacy }
                : null;
        }).OfType<ModelDescriptor>().Concat(result).ToArray();
    }

    internal static IReadOnlyList<string> NewProviderModelIds(ProviderDriverKind driver, IReadOnlyList<ModelDescriptor> models,
        IReadOnlyList<ProviderManifestModel>? live, DateTimeOffset now) =>
        live is null ? [] : models.Where(model => FindLiveModel(driver, model, live) is { Legacy: false, ReleasedAt: { } released } &&
            now >= released && now - released < TimeSpan.FromDays(7)).Select(model => model.Id).ToArray();
}
