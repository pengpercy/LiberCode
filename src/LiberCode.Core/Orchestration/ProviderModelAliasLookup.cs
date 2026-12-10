using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Resolves a model only within the supplied provider instance's catalog.</summary>
public static class ProviderModelAliasLookup
{
    public static ModelDescriptor? Resolve(ProviderInstanceInfo? provider, string id)
    {
        if (provider is null || string.IsNullOrWhiteSpace(id)) return null;
        var models = provider.Models.Where(model => model.Driver == provider.Driver);
        var canonical = models.Where(model => string.Equals(model.Id, id, StringComparison.Ordinal)).Take(2).ToArray();
        if (canonical.Length != 0) return canonical.Length == 1 ? canonical[0] : null;

        var exact = MatchingAliases(StringComparer.Ordinal);
        if (exact.Length != 0) return exact.Length == 1 ? exact[0] : null;

        var folded = MatchingAliases(StringComparer.OrdinalIgnoreCase);
        if (folded.Length != 1) return null;
        // If the spelling could instead be another model's canonical ID, don't
        // interpret it as a fallback alias for the other model.
        return models.Any(model => model.Id != folded[0].Id &&
            string.Equals(model.Id, id, StringComparison.OrdinalIgnoreCase)) ? null : folded[0];

        ModelDescriptor[] MatchingAliases(StringComparer comparer) => models
            .Where(model => model.Aliases?.Contains(id, comparer) == true).Take(2).ToArray();
    }
}
