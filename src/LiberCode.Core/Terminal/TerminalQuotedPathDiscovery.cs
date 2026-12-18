#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace LiberCode.Core.Terminal;

// Discovery is never authority to read a file or run the terminal text.
internal static class TerminalQuotedPathDiscovery
{
    internal sealed record Candidate(string Text, int Start, int End, bool Quoted);
    private const int MaximumRowLength = 8192;
    private const int MaximumPathLength = 1024;
    private const int MaximumCandidates = 64;

    internal static Candidate[] Scan(string row)
    {
        if (row.Length is 0 or > MaximumRowLength || row.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0) return [];
        var quoted = new List<Candidate>();
        int[] open = [-1, -1, -1];
        bool[] wasEscaped = new bool[3];
        var backslashes = 0;
        for (var index = 0; index < row.Length; index++)
        {
            var ch = row[index];
            if (ch == '\\') { backslashes++; continue; }
            var kind = ch switch { '"' => 0, '\'' => 1, '`' => 2, _ => -1 };
            if (kind >= 0)
            {
                var escaped = (backslashes & 1) != 0;
                var edge = escaped ? index - backslashes : index;
                var before = edge == 0 ? '\0' : row[edge - 1];
                var after = index + 1 == row.Length ? '\0' : row[index + 1];
                var opener = open[kind];
                var openerEscaped = wasEscaped[kind];
                open[kind] = -1;
                if (opener >= 0 && (escaped || !openerEscaped) && (!Blank(before) || Blank(after)))
                {
                    var start = opener + 1;
                    var end = escaped && openerEscaped ? index - 1 : index;
                    if (end > start && LooksLikeQuotedPath(row.AsSpan(start, end - start)))
                    {
                        if (quoted.Count >= MaximumCandidates) return [];
                        quoted.Add(new(row[start..end], start, end, true));
                    }
                }
                else if (!(kind == 1 && LatinOrNumber(before) && LatinOrNumber(after) && !HasStringPrefix(row, edge)) &&
                         (!Blank(after) || Blank(before)))
                {
                    open[kind] = index;
                    wasEscaped[kind] = escaped;
                }
            }
            backslashes = 0;
        }

        // Bare relative files are a separate lexical pass. A quote match
        // wins any overlap, preserving spaces and preventing a shortened suffix.
        var results = new List<Candidate>(quoted.Count);
        foreach (var item in quoted)
        {
            if (!results.Exists(previous => Overlaps(previous.Start, previous.End, item.Start, item.End))) results.Add(item);
        }
        for (var start = 0; start < row.Length;)
        {
            if (!BareCharacter(row[start])) { start++; continue; }
            var end = start + 1;
            while (end < row.Length && BareCharacter(row[end])) end++;
            var token = row.AsSpan(start, end - start);
            if (LooksLikeBareRelativeFile(token) &&
                (start == 0 || row[start - 1] is not (':' or '\\' or '\'' or '"' or '`' or '?')) &&
                (end == row.Length || row[end] is not (':' or '\\' or '\'' or '"' or '`' or '?')) &&
                !results.Exists(previous => Overlaps(previous.Start, previous.End, start, end)))
            {
                if (results.Count >= MaximumCandidates) return [];
                results.Add(new(token.ToString(), start, end, false));
            }
            start = end;
        }
        results.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        return results.ToArray();
    }

    private static bool Overlaps(int from, int to, int start, int end) => from < end && start < to;
    private static bool Blank(char c) => c == '\0' || char.IsWhiteSpace(c);
    private static bool LatinOrNumber(char c) => char.IsNumber(c) ||
        char.IsLetter(c) && c <= '\u024f';
    private static bool HasStringPrefix(string row, int beforeQuote)
    {
        var start = beforeQuote;
        while (start > 0 && beforeQuote - start < 2 &&
               char.ToLowerInvariant(row[start - 1]) is 'b' or 'f' or 'r' or 'u') start--;
        return start < beforeQuote && (start == 0 || !(char.IsLetterOrDigit(row[start - 1]) || row[start - 1] == '_'));
    }

    private static bool BareCharacter(char c) => char.IsLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '$' or '+' or '@' ||
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    private static bool LooksLikeBareRelativeFile(ReadOnlySpan<char> token)
    {
        if (token.Length < 4 || token.Length > MaximumPathLength || token[0] is '/' or '.' ||
            token.Contains("//", StringComparison.Ordinal)) return false;
        var split = token.LastIndexOf('/');
        return split > 0 && HasExtension(token[(split + 1)..]);
    }

    private static bool LooksLikeQuotedPath(ReadOnlySpan<char> text)
    {
        if (text.Length is 0 or > MaximumPathLength || text.Contains("://", StringComparison.Ordinal) ||
            text[0] == ' ' || text[^1] == ' ') return false;
        foreach (var c in text)
            if (char.IsControl(c) || c is '<' or '>' or '\uFFFD') return false;
        // Match the complete quoted body, never a substring that appears
        // plausible only after dropping a prefix or malformed delimiter.
        var separator = text.IndexOfAny('/', '\\');
        if (separator == 0 || separator == 1 && text[0] == '~' ||
            separator == 2 && text[1] == ':' && char.IsAsciiLetter(text[0])) return text.Length > separator + 1;
        if (separator > 0)
        {
            foreach (var c in text[..separator])
                if (!char.IsLetterOrDigit(c) && c is not ('.' or '_' or ' ' or '-')) return false;
            return text.Length > separator + 1;
        }
        return HasExtension(text);
    }

    private static bool HasExtension(ReadOnlySpan<char> token)
    {
        var dot = token.LastIndexOf('.');
        if (dot <= 0 || dot + 1 >= token.Length || !char.IsLetter(token[dot + 1])) return false;
        foreach (var c in token[(dot + 1)..])
            if (!char.IsLetterOrDigit(c) && c is not ('_' or '-')) return false;
        return true;
    }
}
