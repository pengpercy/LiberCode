using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ProviderModelUpdateNotice(IReadOnlyList<string> ModelNames, string MinimumVersion)
{
    public static ProviderModelUpdateNotice? Match(IReadOnlyList<ProviderModelUpdateRequirement>? requirements, string query)
    {
        if (requirements is null) return null;
        var term = query.Trim();
        var names = new List<string>();
        Version? highest = null;
        foreach (var entry in requirements)
        {
            if (!entry.Label.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !entry.Slug.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Version.TryParse(entry.MinimumVersion, out var version)) continue;
            names.Add(entry.Label);
            if (highest is null || version > highest) highest = version;
        }
        return highest is null ? null : new(names, highest.ToString());
    }
}
