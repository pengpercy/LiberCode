using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string Claude1MSuffix = "[1m]";
    private static readonly string[] ClaudeEffortRanks = ["low", "medium", "high", "xhigh", "max"];
    private static readonly string[] ClaudeFamilyAliases = ["opus", "sonnet", "haiku", "fable"];

    private static bool HasClaude1MSuffix(string value) => value.EndsWith(Claude1MSuffix, StringComparison.OrdinalIgnoreCase);

    private static string StripClaude1MSuffix(string value) =>
        HasClaude1MSuffix(value) ? value[..^Claude1MSuffix.Length] : value;

    private static bool ClaudeHasContextVariants(string? model) => model is "claude-opus-4-6" or "claude-sonnet-4-6";

    private static bool ClaudeHasHeadlessFastMode(string? model) => model is
        "claude-opus-5" or "claude-opus-5-5" or "claude-fable-5-2";

    internal static bool HasClaudeBlockedFastMode(JsonElement message) =>
        Text(message, "fast_mode_disabled_reason").Length > 0 || Text(message, "fast_mode_state") == "cooldown";

    private static ModelDescriptor ApplyClaudeCapabilities(ModelDescriptor model, ClaudeCatalogEntry? known,
        JsonElement initialization, JsonElement models, JsonElement reportedModel, Version? version)
    {
        // The pinned T3 manifest exposes the Thinking switch for Haiku 4.5.
        // Anthropic documents disable-thinking semantics only on the first-party route.
        var thinking = Field(reportedModel, "supportsThinkingOff").ValueKind == JsonValueKind.True ||
            known?.Id == "claude-haiku-4-5" && Text(Field(initialization, "account"), "apiProvider") == "firstParty";
        var commands = Field(initialization, "commands");
        var workflows = commands.ValueKind == JsonValueKind.Array && commands.EnumerateArray().Any(command =>
            Text(command, "name") == "workflows" && Field(command, "builtin").ValueKind == JsonValueKind.True);
        var ultracode = version >= new Version(2, 1, 284) &&
            (Field(reportedModel, "supportsUltracode").ValueKind == JsonValueKind.True ||
                known is not null && SupportsClaudeUltracode(known.Id) && workflows);
        var fast = ClaudeHasHeadlessFastMode(known?.Id) && version >= new Version(2, 1, 219) &&
            Field(reportedModel, "supportsFastMode").ValueKind == JsonValueKind.True &&
            Text(initialization, "fast_mode_state") is "on" or "off" && !HasClaudeBlockedFastMode(initialization);

        bool ReportedContextVariant(JsonElement item, bool extended)
        {
            var value = Text(item, "value");
            var resolved = Text(item, "resolvedModel");
            var hasSuffix = HasClaude1MSuffix(value) || HasClaude1MSuffix(resolved);
            return hasSuffix == extended && (FindClaudeCatalogEntry(resolved) ?? FindClaudeCatalogEntry(value))?.Id == known?.Id &&
                (string.Equals(StripClaude1MSuffix(model.Id), StripClaude1MSuffix(value), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(StripClaude1MSuffix(model.Id), StripClaude1MSuffix(resolved), StringComparison.OrdinalIgnoreCase));
        }
        // Do not infer 1M from a version number or route name alone. Require both
        // variants of this exact reported route, and only on T3's selectable models.
        var context = ClaudeHasContextVariants(FindClaudeCatalogEntry(model.Id)?.Id) &&
            models.EnumerateArray().Any(item => ReportedContextVariant(item, extended: false)) &&
            models.EnumerateArray().Any(item => ReportedContextVariant(item, extended: true));

        return model with
        {
            SupportsThinkingToggle = thinking,
            SupportsUltracode = ultracode,
            SupportsFastMode = fast,
            ServiceTiers = fast ? [new("standard", "Standard"), new("fast", "Fast")] : null,
            DefaultServiceTier = fast ? "standard" : null,
            ContextWindows = context ? ["200k", "1m"] : null,
            DefaultContextWindow = context ? HasClaude1MSuffix(model.Id) ? "1m" : "200k" : null
        };
    }

    private static ModelDescriptor ApplyClaudeEffortCaps(ModelDescriptor model, JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object || model.EffortLevels.Count == 0 ||
            FindClaudeCatalogEntry(model.Id) is not { } known)
            return model;
        var sources = Field(settings, "sources");
        var documents = sources.ValueKind == JsonValueKind.Array
            ? sources.EnumerateArray().Select(source => Field(source, "settings"))
            : new[] { Field(settings, "effective") }.AsEnumerable();
        var cap = LowestClaudeEffortCap(known.Id, documents);
        return LabelClaudeEffortCap(model with { ClaudeMachineEffortCap = ClaudeEffortRanks[cap] }, cap);
    }

    private static int LowestClaudeEffortCap(string model, IEnumerable<JsonElement> documents, int baseline = 4) =>
        documents.Select(document => ClaudeEffortCapForSource(model, document))
            .Where(rank => rank >= 0).Append(baseline).Min();

    private static int ClaudeEffortCapForSource(string model, JsonElement document)
    {
        var perModel = Field(document, "modelSettings");
        var sourceCap = -1;
        if (perModel.ValueKind == JsonValueKind.Object)
            foreach (var pair in perModel.EnumerateObject())
            {
                if (ResolveClaudeEffortCapKey(pair.Name) != model) continue;
                var rank = Array.IndexOf(ClaudeEffortRanks, Text(pair.Value, "maxEffortLevel"));
                if (rank >= 0) sourceCap = sourceCap < 0 ? rank : Math.Min(sourceCap, rank);
            }
        return sourceCap >= 0 ? sourceCap : Array.IndexOf(ClaudeEffortRanks, Text(document, "maxEffortLevel"));
    }

    private static ModelDescriptor LabelClaudeEffortCap(ModelDescriptor model, int cap)
    {
        if (cap == ClaudeEffortRanks.Length - 1) return model;
        var availableCap = model.EffortLevels.Select(level => Array.IndexOf(ClaudeEffortRanks, level))
            .Where(rank => rank >= 0 && rank <= cap).DefaultIfEmpty(-1).Max();
        if (availableCap < 0) return model;

        var capLabel = ClaudeEffortLabel(ClaudeEffortRanks[availableCap]);
        var options = model.EffortLevels.Select(level =>
        {
            var displayed = Array.IndexOf(ClaudeEffortRanks, level);
            var sent = Array.IndexOf(ClaudeEffortRanks, ClaudeWireEffort(level, model.Id));
            var label = ClaudeEffortLabel(level);
            return new ModelEffortOption(level, displayed > availableCap && sent > availableCap
                ? $"{label} (capped to {capLabel})" : label);
        }).ToArray();
        return model with { EffortOptions = options };
    }

    private static string ClaudeEffortLabel(string level) => level switch
    {
        "low" => "Low", "medium" => "Medium", "high" => "High", "xhigh" => "Extra High",
        "max" => "Max", "ultrathink" => "Ultrathink", "default" => "Default", _ => level
    };

    private static string? ResolveClaudeEffortCapKey(string key)
    {
        var lowered = key.Trim().ToLowerInvariant();
        var alias = StripClaude1MSuffix(lowered);
        if (ClaudeFamilyAliases.Contains(alias, StringComparer.Ordinal))
            return FindClaudeCatalogEntry(alias)?.Id;
        return ClaudeCatalog.Where(entry => lowered.Contains(entry.Id, StringComparison.Ordinal))
            .OrderByDescending(entry => entry.Id.Length).FirstOrDefault()?.Id;
    }

    internal static string ClaudeWireModel(ModelSelection selection)
    {
        var model = selection.ModelId;
        if (!ClaudeHasContextVariants(FindClaudeCatalogEntry(model)?.Id)) return model;
        return selection.ContextWindow switch
        {
            "1m" => StripClaude1MSuffix(model) + Claude1MSuffix,
            "200k" => StripClaude1MSuffix(model),
            _ => model
        };
    }
}
