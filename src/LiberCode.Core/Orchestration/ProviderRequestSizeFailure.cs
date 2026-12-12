using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

/// <summary>Classifies a terminal provider failure without retaining gateway response data.</summary>
public static class ProviderRequestSizeFailure
{
    private static readonly Regex Status = new(
        @"^\s*(?:(?:API Error|Error|HTTP|(?:unexpected\s+)?status)(?:\s*:)?\s*)?413\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    public static bool IsOversized(string? message)
    {
        if (string.IsNullOrEmpty(message)) return false;
        var prefix = message.AsSpan(0, Math.Min(message.Length, 4096));
        return Status.IsMatch(prefix);
    }
}
