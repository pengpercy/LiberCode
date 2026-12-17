using System.Text;

namespace LiberCode.Core.Projects;

public static class NewProjectFolderSlug
{
    public const int MaximumTitleLength = 1024;
    public const int MaximumSlugLength = 64;

    /// <summary>Derives one portable ASCII basename. No path or filesystem access.</summary>
    public static bool TryCreate(string? title, out string slug)
    {
        slug = "";
        if (title is null || title.Length > MaximumTitleLength) return false;

        var folded = new StringBuilder(title.Length);
        foreach (var ch in title)
        {
            var replacement = ch switch
            {
                'Ŀ' or 'Ł' => "L", 'ŀ' or 'ł' => "l", 'ŉ' or 'ŋ' => "n",
                'Đ' or 'Ð' => "D", 'đ' or 'ð' => "d", 'ß' => "ss", 'ẞ' => "SS",
                'Ø' => "O", 'ø' => "o", 'Æ' => "AE", 'æ' => "ae", 'Œ' => "OE", 'œ' => "oe",
                'Þ' => "TH", 'þ' => "th", 'Ħ' => "H", 'ħ' => "h", 'ı' => "i", 'ĸ' => "q",
                'Ŋ' => "N", 'Ŧ' => "T", 'ŧ' => "t",
                _ => null,
            };
            if (replacement is null) folded.Append(ch);
            else folded.Append(replacement);
        }

        string decomposed;
        try { decomposed = folded.ToString().Normalize(NormalizationForm.FormKD).ToLowerInvariant(); }
        catch (ArgumentException) { return false; }

        Span<char> result = stackalloc char[MaximumSlugLength];
        var length = 0;
        var separator = false;
        foreach (var ch in decomposed)
        {
            if (ch is >= '\u0300' and <= '\u036f') continue;
            if (!char.IsAsciiLetterLower(ch) && !char.IsAsciiDigit(ch))
            {
                separator = length != 0;
                continue;
            }
            if (separator)
            {
                // If the 64th character would be a hyphen, truncation
                // removes it rather than skipping the first following letter.
                if (length + 1 == result.Length) break;
                result[length++] = '-';
                separator = false;
            }
            result[length++] = ch;
            if (length == result.Length) break;
        }

        if (length == 0) { slug = "project"; return true; }
        slug = new string(result[..length]);
        if (slug is "con" or "prn" or "aux" or "nul" ||
            slug.Length == 4 && slug[3] is >= '1' and <= '9' &&
            (slug.StartsWith("com", StringComparison.Ordinal) || slug.StartsWith("lpt", StringComparison.Ordinal)))
            slug += "-project";
        return true;
    }
}
