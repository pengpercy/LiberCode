using System.Globalization;

namespace LiberCode.Core.Orchestration;

// A local reference is not evidence the PR exists, or an authorization to open or link it.
public static class LocalPullRequestNumberResolution
{
    public readonly record struct Reference(long Number, string Url);

    public static Reference? Resolve(string? verifiedRoute, string input)
    {
        if (input.Length > 160 ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute(verifiedRoute) is not { Host: "github.com" } repository)
            return null;
        var digits = input.AsSpan().Trim();
        if (digits.IsEmpty) return null;
        if (digits[0] == '#') digits = digits[1..];
        if (digits.IsEmpty) return null;
        foreach (var digit in digits)
            if (digit is < '0' or > '9') return null;
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number is < 1 or > 9_007_199_254_740_991) return null;
        return new(number, $"https://github.com/{repository.Path}/pull/{number.ToString(CultureInfo.InvariantCulture)}");
    }
}
