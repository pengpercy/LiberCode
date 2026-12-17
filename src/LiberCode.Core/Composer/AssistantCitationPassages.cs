namespace LiberCode.Core.Composer;

public readonly record struct AssistantCitationPassage(string Text, int Start, int End);

/// <summary>Extracts literal passages indexed in the original text after CRLF normalization.</summary>
public static class AssistantCitationPassages
{
    private const int SourceLimit = 120_000;
    private const int PassageLimit = 8_000;
    private const int CountLimit = 256;

    public static bool TryExtract(string? markdown, out IReadOnlyList<AssistantCitationPassage> passages)
    {
        passages = [];
        if (markdown is null || markdown.Length > SourceLimit) return false;
        var source = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            if (char.IsHighSurrogate(ch))
            {
                if (++i >= source.Length || !char.IsLowSurrogate(source[i])) return false;
            }
            else if (char.IsLowSurrogate(ch) || char.IsControl(ch) && ch is not ('\n' or '\t' or '\v' or '\f'))
                return false;
        }

        List<AssistantCitationPassage> found = [];
        for (var start = 0; start < source.Length;)
        {
            var end = start;
            while (end < source.Length && (source[end] != '\n' || end + 1 == source.Length || source[end + 1] != '\n')) end++;
            var next = end;
            while (next < source.Length && source[next] == '\n') next++;
            while (start < end && Space(source[start])) start++;
            while (end > start && Space(source[end - 1])) end--;
            if (end - start > PassageLimit)
            {
                end = start + PassageLimit;
                if (char.IsHighSurrogate(source[end - 1])) end--;
                while (end > start && Space(source[end - 1])) end--;
            }

            if (start < end)
            {
                if (found.Count == CountLimit) return false;
                found.Add(new(source[start..end], start, end));
            }
            start = next;
        }
        passages = found.AsReadOnly();
        return true;
    }

    private static bool Space(char ch) => ch is '\t' or '\n' or '\v' or '\f' or ' ' or
        '\u00A0' or '\u1680' or >= '\u2000' and <= '\u200A' or '\u2028' or '\u2029' or
        '\u202F' or '\u205F' or '\u3000' or '\uFEFF';
}
