using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Orchestration;

public sealed record ShortcutProfileRule(string Command, string Key, string? When = null);

/// <summary>Ordered rule data only: this service never registers, evaluates, or runs a command.</summary>
public static class OrderedShortcutProfile
{
    public static string Signature(IReadOnlyList<ShortcutProfileRule> defaults, int maximum)
    {
        var source = new StringBuilder();
        Add(maximum.ToString(CultureInfo.InvariantCulture));
        foreach (var rule in defaults)
        {
            Add(rule.Command);
            Add(rule.Key);
            Add(rule.When);
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToString())).AsSpan(0, 8));

        void Add(string? value)
        {
            source.Append((value?.Length ?? -1).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }
    }

    public static IReadOnlyList<ShortcutProfileRule> Merge(IReadOnlyList<ShortcutProfileRule> defaults,
        IReadOnlyList<ShortcutProfileRule> overrides, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        var replaced = overrides.Select(rule => rule.Command).ToHashSet(StringComparer.Ordinal);
        return defaults.Where(rule => !replaced.Contains(rule.Command)).Concat(overrides).TakeLast(maximum).ToArray();
    }

    public static IReadOnlyList<ShortcutProfileRule> Extract(IReadOnlyList<ShortcutProfileRule> defaults,
        IReadOnlyList<ShortcutProfileRule> resolved, int maximum)
    {
        var source = defaults.ToLookup(rule => rule.Command, StringComparer.Ordinal);
        var changed = resolved.GroupBy(rule => rule.Command, StringComparer.Ordinal)
            .Where(group => !group.SequenceEqual(source[group.Key])).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var compact = resolved.Where(rule => changed.Contains(rule.Command)).ToArray();
        if (compact.Length >= resolved.Count) return resolved;

        // Exact sequence is conservative: it also covers layout aliases and an
        // eventual consumer transforming chords into the same effective chord.
        return Merge(defaults, compact, maximum).SequenceEqual(resolved) ? compact : resolved;
    }
}
