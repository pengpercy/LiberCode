using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private sealed record ClaudeCatalogEntry(string Id, string Label, string[] Aliases, string[] Efforts,
        string DefaultEffort, string MinimumVersion, bool IsLegacy);

    // Reasoning metadata from T3's bundled Claude manifest (82eacef9). Runtime-only
    // settings that LiberCode does not implement are not offered as working toggles.
    private static readonly ClaudeCatalogEntry[] ClaudeCatalog =
    [
        new("claude-opus-5-5", "Claude Opus 5.5", ["opus", "opus-5.5", "claude-opus-5.5"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", "2.1.280", false),
        new("claude-sonnet-5-5", "Claude Sonnet 5.5", ["sonnet", "sonnet-5.5", "claude-sonnet-5.5"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "high", "2.1.284", false),
        new("claude-fable-5-2", "Claude Fable 5.2", ["fable", "fable-5.2", "claude-fable-5.2"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", "2.1.321", false),
        new("claude-fable-5-1", "Claude Fable 5.1", ["fable-5.1", "claude-fable-5.1"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", "2.1.257", true),
        new("claude-fable-5", "Claude Fable 5", [], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", "2.1.169", true),
        new("claude-opus-5", "Claude Opus 5", ["opus-5", "claude-opus-5.0", "claude-opus-5-0"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "high", "2.1.219", true),
        new("claude-opus-4-8", "Claude Opus 4.8", ["opus-4.8", "claude-opus-4.8"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "high", "2.1.154", true),
        new("claude-opus-4-7", "Claude Opus 4.7", ["opus-4.7", "claude-opus-4.7"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "xhigh", "2.1.111", true),
        new("claude-opus-4-6", "Claude Opus 4.6", ["opus-4.6", "claude-opus-4.6", "claude-opus-4-6-20251117"], ["low", "medium", "high", "max", "ultrathink"], "high", "", true),
        new("claude-opus-4-5", "Claude Opus 4.5", [], ["low", "medium", "high", "max"], "high", "", true),
        new("claude-sonnet-5", "Claude Sonnet 5", ["sonnet-5", "claude-sonnet-5.0", "claude-sonnet-5-0"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "high", "", true),
        new("claude-sonnet-4-6", "Claude Sonnet 4.6", ["sonnet-4.6", "claude-sonnet-4.6", "claude-sonnet-4-6-20251117"], ["low", "medium", "high", "max", "ultrathink"], "high", "", true),
        new("claude-haiku-5-5", "Claude Haiku 5.5", ["haiku", "haiku-5.5", "claude-haiku-5.5"], ["low", "medium", "high", "xhigh", "max", "ultrathink"], "medium", "2.1.293", false),
        new("claude-haiku-4-5", "Claude Haiku 4.5", ["haiku-4.5", "claude-haiku-4.5", "claude-haiku-4-5-20251001"], [], "", "", true),
    ];

    private static string StripClaudeContextSuffix(string value) =>
        Regex.Replace(value.Trim(), @"\[[^\]]*\]$", "").Trim();

    private static string StripClaudeRouteDecoration(string value) =>
        Regex.Replace(Regex.Replace(Regex.Replace(StripClaudeContextSuffix(value),
            @"^(?:[a-z-]+\.)?anthropic\.", ""), @"-v\d+(?::\d+)?$", ""), @"@[^@]*$", "");

    private static ClaudeCatalogEntry? FindClaudeCatalogEntry(string value)
    {
        var normalized = StripClaudeRouteDecoration(value);
        var undated = Regex.Replace(normalized, @"-\d{8}$", "");
        return ClaudeCatalog.FirstOrDefault(entry =>
            string.Equals(normalized, entry.Id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(undated, entry.Id, StringComparison.OrdinalIgnoreCase) ||
            entry.Aliases.Contains(normalized, StringComparer.OrdinalIgnoreCase));
    }

    private static bool SupportedBy(ClaudeCatalogEntry entry, Version? version) =>
        entry.MinimumVersion.Length == 0 || version is not null && version >= Version.Parse(entry.MinimumVersion);

    private static bool SupportsClaudeFast(string id) => id is "claude-fable-5-2" or "claude-opus-5-5" or "claude-opus-5" or
        "claude-opus-4-8" or "claude-opus-4-7" or "claude-opus-4-6" or "claude-opus-4-5";

    private static bool SupportsClaudeUltracode(string id) => id is "claude-fable-5-2" or "claude-fable-5-1" or "claude-fable-5" or
        "claude-opus-5-5" or "claude-opus-5" or "claude-opus-4-8" or "claude-sonnet-5-5" or "claude-haiku-5-5";

    private static ModelDescriptor DescribeClaudeModel(ClaudeCatalogEntry entry, string id, string? additionalAlias = null, JsonElement item = default)
    {
        var fast = SupportsClaudeFast(entry.Id);
        return new(id, entry.Label, ProviderDriverKind.Claude, entry.Efforts, entry.DefaultEffort,
            SupportsFastMode: fast,
            ShortName: item.ValueKind == JsonValueKind.Object ? Text(item, "shortName") : null,
            IsLegacy: entry.IsLegacy,
            Aliases: entry.Aliases.Append(entry.Id).Append(additionalAlias ?? "")
                .Where(alias => alias.Length > 0 && !string.Equals(alias, id, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            ServiceTiers: fast ? [new("standard", "Standard"), new("fast", "Fast")] : null,
            DefaultServiceTier: fast ? "standard" : null,
            SupportsThinkingToggle: item.ValueKind == JsonValueKind.Object && Field(item, "supportsThinkingOff").ValueKind == JsonValueKind.True,
            SupportsUltracode: (item.ValueKind == JsonValueKind.Object && Field(item, "supportsUltracode").ValueKind == JsonValueKind.True) ||
                (entry.Efforts.Contains("xhigh") && SupportsClaudeUltracode(entry.Id)));
    }

    private static IReadOnlyList<ModelDescriptor> CreateClaudeCatalog(JsonElement reported, Version? version)
    {
        var dynamicModels = new List<ModelDescriptor>();
        var knownModels = new Dictionary<string, ModelDescriptor>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (reported.ValueKind == JsonValueKind.Array)
            foreach (var item in reported.EnumerateArray())
            {
                var id = Text(item, "value").Trim();
                if (id.Length == 0 || id == "default" || !seen.Add(id)) continue;
                var resolved = Text(item, "resolvedModel").Trim();
                var known = FindClaudeCatalogEntry(resolved) ?? (resolved.Length == 0 ? FindClaudeCatalogEntry(id) : null);
                // If a family alias does not report a resolved slug, read the model
                // name first; do not guess that an old CLI alias means today's model.
                if (resolved.Length == 0 && id is "opus" or "sonnet" or "haiku" or "fable")
                    known = ClaudeCatalog.FirstOrDefault(entry => string.Equals(entry.Label, Text(item, "displayName").Trim(),
                        StringComparison.OrdinalIgnoreCase)) ?? (known is not null && SupportedBy(known, version) ? known : null);
                if (known is not null)
                {
                    if (knownModels.ContainsKey(known.Id) || (version is not null && !SupportedBy(known, version))) continue;
                    // Preserve reported routing for cloud backends; where the CLI
                    // reports a first-party specific ID, use it instead of a loose alias.
                    var wireId = resolved.Length > 0 && resolved.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(resolved, StripClaudeRouteDecoration(resolved), StringComparison.Ordinal) ? resolved : id;
                    knownModels.Add(known.Id, DescribeClaudeModel(known, wireId, id, item));
                    continue;
                }
                var efforts = Field(item, "supportsEffort").ValueKind == JsonValueKind.True
                    ? StringArray(Field(item, "supportedEffortLevels"),
                        value => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "")
                        .Where(value => value is "low" or "medium" or "high" or "xhigh" or "max")
                        .Distinct(StringComparer.Ordinal).ToArray() : [];
                // Unresolved bare aliases are not extra picker rows without capabilities.
                if (resolved.Length == 0 && efforts.Length == 0 && id is "opus" or "sonnet" or "haiku" or "fable")
                    continue;
                dynamicModels.Add(Model(ProviderDriverKind.Claude, id, Text(item, "displayName")) with
                {
                    ShortName = Text(item, "shortName") is { Length: > 0 } shortName ? shortName : null,
                    IsLegacy = Field(item, "isLegacy").ValueKind == JsonValueKind.True,
                    EffortLevels = efforts.Length > 0 ? ["default", .. efforts] : [],
                    DefaultEffort = efforts.Length > 0 ? "default" : "",
                    Aliases = resolved.Length > 0 && resolved != id ? [resolved] : null,
                    SupportsThinkingToggle = Field(item, "supportsThinkingOff").ValueKind == JsonValueKind.True,
                    SupportsUltracode = Field(item, "supportsUltracode").ValueKind == JsonValueKind.True
                });
            }
        // Match T3's stable catalog order; detected-only entries follow in
        // the order returned by the CLI. Keep any discovered wire route.
        var includeBundledFallback = version is not null || knownModels.Count + dynamicModels.Count == 0;
        foreach (var entry in ClaudeCatalog)
            if (includeBundledFallback && SupportedBy(entry, version) && !knownModels.ContainsKey(entry.Id))
                knownModels.Add(entry.Id, DescribeClaudeModel(entry, entry.Id));
        return ClaudeCatalog.Select(entry => knownModels.GetValueOrDefault(entry.Id)).OfType<ModelDescriptor>()
            .Concat(dynamicModels).ToArray();
    }

    internal static string ClaudeWireEffort(string effort, string model)
    {
        var known = FindClaudeCatalogEntry(model);
        return (known?.Id, effort) switch
        {
            ("claude-sonnet-4-6", "max") => "high",
            ("claude-opus-4-7", "xhigh") => "max",
            _ => effort
        };
    }
}
