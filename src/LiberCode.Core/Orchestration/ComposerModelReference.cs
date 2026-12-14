namespace LiberCode.Core.Orchestration;

/// <summary>Model wire references shared by the native composer and transcript.</summary>
public static class ComposerModelReference
{
    private const string Prefix = "model:";
    private const int InstanceLimit = 128;
    private const int ModelLimit = 256;

    public static bool CanFormat(ReadOnlySpan<char> instance, ReadOnlySpan<char> model) =>
        IsInstance(instance) && IsModel(model);

    public static string? Format(string instance, string model) =>
        CanFormat(instance, model) ? $"{Prefix}{instance}/{model}" : null;

    public readonly record struct Match(int InstanceStart, int ModelStart, int End);

    public static bool TryRead(ReadOnlySpan<char> text, int start, out Match match)
    {
        match = default;
        if ((uint)start >= (uint)text.Length || !text[start..].StartsWith(Prefix, StringComparison.Ordinal) ||
            start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not (',' or '(' or '[' or '"' or '\''))
            return false;

        var instance = start + Prefix.Length;
        var slash = instance;
        while (slash < text.Length && slash - instance <= InstanceLimit && IsInstanceCharacter(text[slash])) slash++;
        if (slash >= text.Length || text[slash] != '/' || !IsInstance(text[instance..slash])) return false;
        var model = slash + 1;
        var end = model;
        var depth = 0;
        while (end < text.Length)
        {
            var c = text[end];
            if (IsSeparator(c) || depth == 0 && c is ';' or ':' or '!' or '?' or ')' or ']') break;
            if (end - model >= ModelLimit) return false;
            if (c == '[') depth++;
            else if (c == ']') depth--;
            else if (!IsModelCharacter(c)) return false;
            end++;
        }

        // Keep balanced variant suffixes, but leave the original no-space
        // prose delimiters to Markdown (e.g. model:codex/slug;next).
        while (end > model && text[end - 1] == '.') end--;
        if (depth != 0 || !IsModel(text[model..end])) return false;
        match = new(instance, model, end);
        return true;
    }

    private static bool IsInstance(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > InstanceLimit || !char.IsAsciiLetter(value[0])) return false;
        foreach (var c in value)
            if (!IsInstanceCharacter(c)) return false;
        return true;
    }

    private static bool IsModel(ReadOnlySpan<char> value)
    {
        if (value.Length is 0 or > ModelLimit || value[^1] == '.') return false;
        var depth = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (IsModelCharacter(c)) continue;
            if (c == '[')
            {
                if (i == 0 || ++depth > 8) return false;
            }
            else if (c != ']' || depth == 0 || value[i - 1] == '[') return false;
            else depth--;
        }
        return depth == 0;
    }

    private static bool IsModelCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/';

    private static bool IsInstanceCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
    private static bool IsSeparator(char c) => char.IsWhiteSpace(c) || c is ',' or '"' or '\'';
}
