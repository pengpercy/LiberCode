using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

internal sealed record ProviderManifestModel(string Id, string Label, bool Legacy, Version? Minimum, Version? Maximum,
    DateTimeOffset? ReleasedAt, IReadOnlyList<string> Aliases)
{
    public bool IsCompatible(Version? version) => Minimum is null && Maximum is null ||
        version is not null && (Minimum is null || version >= Minimum) && (Maximum is null || version < Maximum);
}

internal sealed record ProviderManifestSnapshot(DateTimeOffset UpdatedAt,
    IReadOnlyDictionary<ProviderDriverKind, IReadOnlyList<ProviderManifestModel>> Catalogs)
{
    internal static readonly DateTimeOffset BundledDate = new(2026, 12, 2, 21, 0, 0, TimeSpan.Zero);
    public static readonly ProviderManifestSnapshot Bundled = new(BundledDate,
        new Dictionary<ProviderDriverKind, IReadOnlyList<ProviderManifestModel>>());

    public IReadOnlyList<ProviderManifestModel>? Catalog(ProviderDriverKind driver) => Catalogs.GetValueOrDefault(driver);

    internal static ProviderManifestSnapshot? Parse(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 24 });
            return Parse(document.RootElement);
        }
        catch (JsonException) { return null; }
    }

    private static ProviderManifestSnapshot? Parse(JsonElement root)
    {
        if (Field(root, "version") is not { ValueKind: JsonValueKind.Number } version || !version.TryGetInt32(out var revision) || revision != 1 ||
            Field(root, "currentModels").ValueKind != JsonValueKind.Object ||
            Field(root, "providers") is not { ValueKind: JsonValueKind.Object } providers ||
            Date(root, "updatedAt") is not { } timestamp) return null;
        var catalogs = new Dictionary<ProviderDriverKind, IReadOnlyList<ProviderManifestModel>>();
        foreach (var (driver, key, adapterKey) in new[]
        {
            (ProviderDriverKind.Codex, "codex", "codex"), (ProviderDriverKind.Claude, "claudeAgent", "claudeCode")
        })
        {
            var provider = Field(providers, key);
            if (provider.ValueKind == JsonValueKind.Undefined) continue;
            if (provider.ValueKind != JsonValueKind.Object ||
                Field(provider, "models") is not { ValueKind: JsonValueKind.Array } models ||
                models.GetArrayLength() is < 1 or > 512 ||
                Field(provider, "profiles") is not { ValueKind: JsonValueKind.Object } profiles) return null;
            var rows = new List<ProviderManifestModel>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var model in models.EnumerateArray())
            {
                var id = String(model, "slug");
                var name = String(model, "name");
                var status = String(model, "status");
                var profile = String(model, "profile");
                if (!ValidId(id) || !seen.Add(id) || name.Length is < 1 or > 160 || name.Any(char.IsControl) ||
                    status is not ("current" or "legacy") || profile.Length > 0 && !profiles.TryGetProperty(profile, out _)) return null;
                var compatibility = Field(Field(model, "adapter"), adapterKey);
                if (!ReadGate(compatibility, "minVersion", out var minimum) ||
                    !ReadGate(compatibility, "maxVersionExclusive", out var maximum) ||
                    minimum is not null && maximum is not null && minimum >= maximum) return null;
                var aliases = Field(model, "aliases") is { ValueKind: JsonValueKind.Array } values
                    ? values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString()!).Where(ValidId).Take(32).ToArray()
                    : [];
                rows.Add(new(id, name, status == "legacy", minimum, maximum, Date(model, "releasedAt"), aliases));
            }
            var defaultModel = String(Field(provider, "defaults"), "chat");
            if (defaultModel.Length > 0 && !seen.Contains(defaultModel)) return null;
            catalogs[driver] = rows;
        }
        return catalogs.Count == 0 ? null : new(timestamp, catalogs);
    }

    internal static Version? StableVersion(string input)
    {
        var value = input.Trim().TrimStart('v');
        var build = value.IndexOf('+');
        if (build >= 0) value = value[..build];
        return value.Count(ch => ch == '.') == 2 && Version.TryParse(value, out var version) ? version : null;
    }

    private static bool ReadGate(JsonElement value, string key, out Version? version)
    {
        version = StableVersion(String(value, key));
        return Field(value, key).ValueKind == JsonValueKind.Undefined || version is not null;
    }

    private static DateTimeOffset? Date(JsonElement value, string key) =>
        DateTimeOffset.TryParse(String(value, key), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;
    private static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item : default;
    private static string String(JsonElement value, string key) =>
        Field(value, key) is { ValueKind: JsonValueKind.String } item ? item.GetString()!.Trim() : "";
    private static bool ValidId(string value) => value.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '/' or ':' or '@');
}
