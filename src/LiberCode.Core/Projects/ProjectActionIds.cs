using System.Globalization;
using System.Text;

namespace LiberCode.Core.Projects;

/// <summary>Names only new project actions; persisted and edited IDs are not normalized.</summary>
public static class ProjectActionIds
{
    private const int MaximumLength = 24;

    public static string? Next(string name, IEnumerable<string> existingIds)
    {
        var letters = new StringBuilder(MaximumLength);
        var delimiter = false;
        foreach (var c in name.ToLowerInvariant())
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                delimiter = letters.Length > 0;
                continue;
            }
            if (delimiter && letters.Length < MaximumLength) letters.Append('-');
            if (letters.Length == MaximumLength) break;
            letters.Append(c);
            delimiter = false;
        }
        var stem = letters.ToString().TrimEnd('-');
        if (stem.Length == 0) stem = "script";
        var taken = new HashSet<string>(existingIds, StringComparer.Ordinal);
        if (!taken.Contains(stem)) return stem;
        for (var index = 2; index < 10_000; index++)
        {
            var suffix = "-" + index.ToString(CultureInfo.InvariantCulture);
            var head = stem[..Math.Min(stem.Length, MaximumLength - suffix.Length)];
            if (!taken.Contains(head + suffix)) return head + suffix;
        }

        // An exhausted scope must not request an ID that may already be taken.
        return null;
    }
}
