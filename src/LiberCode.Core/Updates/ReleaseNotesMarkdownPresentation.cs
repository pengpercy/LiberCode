using System.Buffers;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Updates;

public static partial class ReleaseNotesPresentation
{
    public sealed record RawGitHubChanges(string Text, int TotalItems);

    // A selected stable offer may already contain GitHub's raw chronological
    // change list. Recognize a small exact envelope, never interpret its
    // contents as markup or turn its footer into navigation authority.
    public static RawGitHubChanges? VisibleGitHubMarkdown(string notes)
    {
        if (notes.Length is 0 or > 131_072 || !notes.StartsWith("- ", StringComparison.Ordinal) ||
            !OrdinaryReleaseNotesText(notes))
            return null;
        var normalized = notes.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.Contains('\r')) return null;
        var lines = normalized.Split('\n');
        if (lines.Length > 1024) return null;

        var recent = new Queue<string>(8);
        var count = 0;
        var index = 0;
        while (index < lines.Length && IsConventionalChangeLine(lines[index]))
        {
            if (++count > 512) return null;
            if (recent.Count == 8) recent.Dequeue();
            recent.Enqueue(lines[index++][2..]);
        }
        if (count == 0) return null;
        SkipEmpty();
        if (index < lines.Length && lines[index] == "## New Contributors")
        {
            index++;
            SkipEmpty();
            var contributors = 0;
            while (index < lines.Length && IsNewContributorLine(lines[index]))
            {
                if (++contributors > 256) return null;
                index++;
            }
            if (contributors == 0) return null;
            SkipEmpty();
        }

        if (index >= lines.Length || !IsLiteralCompareFooter(lines[index++])) return null;
        SkipEmpty();
        if (index != lines.Length) return null;
        return new RawGitHubChanges(string.Join('\n', recent.Reverse().Select(item => "• " + item)), count);

        void SkipEmpty()
        {
            while (index < lines.Length && lines[index].Length == 0) index++;
        }
    }

    private static bool IsConventionalChangeLine(string line)
    {
        if (line.Length is < 6 or > 222 || !line.StartsWith("- ", StringComparison.Ordinal) ||
            char.IsWhiteSpace(line[^1])) return false;
        var colon = line.IndexOf(':', 2);
        if (colon < 3 || colon + 2 >= line.Length || line[colon + 1] != ' ' ||
            char.IsWhiteSpace(line[colon + 2])) return false;
        var title = line.AsSpan(2, colon - 2);
        var parenthesis = title.IndexOf('(');
        if (parenthesis >= 0)
        {
            if (title[^1] != ')' || !SafeReleaseToken(title[(parenthesis + 1)..^1], 64)) return false;
            title = title[..parenthesis];
        }
        return title is "feat" or "fix" or "docs" or "refactor" or "perf" or "test" or "build" or "ci" or "chore" or "style" or "revert";
    }

    private static bool IsNewContributorLine(string line)
    {
        const string start = "- @";
        const string separator = " made their first contribution in #";
        if (line.Length > 160 || !line.StartsWith(start, StringComparison.Ordinal)) return false;
        var marker = line.IndexOf(separator, start.Length, StringComparison.Ordinal);
        if (marker < 0) return false;
        var user = line.AsSpan(start.Length, marker - start.Length);
        var number = line.AsSpan(marker + separator.Length);
        if (user.Length is 0 or > 39 || !char.IsAsciiLetterOrDigit(user[0]) || !char.IsAsciiLetterOrDigit(user[^1]) ||
            number.Length is 0 or > 12 || number[0] == '0') return false;
        foreach (var c in user)
            if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
        foreach (var c in number)
            if (!char.IsAsciiDigit(c)) return false;
        return true;
    }

    private static bool IsLiteralCompareFooter(string line)
    {
        const string prefix = "**Full Changelog**: https://github.com/";
        if (line.Length > 512 || !line.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var path = line[prefix.Length..].Split('/');
        if (path.Length != 4 || path[2] != "compare" ||
            !SafeReleaseToken(path[0], 100) || !SafeReleaseToken(path[1], 100)) return false;
        var range = path[3].AsSpan();
        var separator = range.IndexOf("...", StringComparison.Ordinal);
        return separator > 0 && !range[(separator + 3)..].Contains("...", StringComparison.Ordinal) &&
            SafeReleaseToken(range[..separator], 128) && SafeReleaseToken(range[(separator + 3)..], 128);
    }

    private static bool SafeReleaseToken(ReadOnlySpan<char> token, int maximum)
    {
        if (token.Length is 0 || token.Length > maximum || !char.IsAsciiLetterOrDigit(token[0]) ||
            !char.IsAsciiLetterOrDigit(token[^1])) return false;
        foreach (var c in token)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        return true;
    }

    private static bool OrdinaryReleaseNotesText(string text)
    {
        var span = text.AsSpan();
        while (!span.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(span, out var rune, out var length) != OperationStatus.Done || rune.Value == 0xfffd)
                return false;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                if (rune.Value is not ('\r' or '\n')) return false;
            }
            span = span[length..];
        }
        return true;
    }
}
