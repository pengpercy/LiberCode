namespace LiberCode.Core.Orchestration;

/// <summary>Display-only extraction for a collapsed running command; never evaluates command text.</summary>
public static class CommandActivityProgram
{
    public static string? FromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Length > 8192) return null;
        return Extract(command.AsSpan().Trim(), 0);
    }

    private static string? Extract(ReadOnlySpan<char> text, int depth)
    {
        if (depth > 3) return null;
        string? wrapper = null, wrapperName = null;
        var skippingRedirect = false;
        for (var i = 0; i < 12; i++)
        {
            var trimmed = text.TrimStart();
            if ((skippingRedirect || wrapper is not null) && CrossesLine(text, trimmed))
                return null;
            text = trimmed;
            if (text.StartsWith("#", StringComparison.Ordinal))
            {
                if (skippingRedirect || wrapper is not null) return null;
                var newline = text.IndexOfAny('\r', '\n');
                if (newline < 0) return null;
                text = text[(newline + 1)..];
                continue;
            }
            switch (TakeRedirect(ref text))
            {
                case Redirect.Invalid: return null;
                case Redirect.Consumed:
                    skippingRedirect = true;
                    continue;
            }
            if (TakeWord(ref text) is not { } word) return null;
            var wasCommand = wrapper == "command";
            if (wrapper is not null && word.StartsWith('-'))
            {
                if (wrapper == "command" && word is ("-v" or "-V")) return null;
                if (wrapper == "command" && word == "-p") continue;
                if (word != "--") return wrapperName;
                wrapper = null;
                continue;
            }
            wrapper = null;
            if (word.Contains('=')) continue; // POSIX environment assignment before the program.
            if (word == ".") word = "source"; // POSIX dot command; only the display heuristic treats these alike.
            var slash = word.LastIndexOfAny(['/', '\\']);
            var name = word[(slash + 1)..];
            if (name.Length is 0 or > 72 || !char.IsAsciiLetterOrDigit(name[0]) ||
                name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-' or '+'))) return null;
            var stem = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            if (word is "if" or "then" or "else" or "elif" or "fi" or "for" or "while" or "until" or "case" or "do" or "done")
                return null;
            if (word is "cd" or "source")
            {
                // Recognize only direct setup followed by an unambiguous && delimiter.
                // Unknown syntax stays a generic shell activity, never a guessed program.
                if (TakeWord(ref text) is not { } destination || destination.StartsWith('-')) return null;
                text = text.TrimStart();
                if (!text.StartsWith("&&", StringComparison.Ordinal)) return null;
                text = text[2..];
                continue;
            }
            var following = text.TrimStart();
            if (stem is ("env" or "command" or "exec" or "nohup") ||
                (word == "sudo" && wasCommand || word == "builtin") &&
                !CrossesLine(text, following) && TakeRedirect(ref following) != Redirect.None)
            {
                wrapper = stem;
                wrapperName = name;
                continue;
            }
            if (stem is "sh" or "bash" or "zsh" or "dash" or "ksh" or "fish")
            {
                for (var j = 0; j < 7 && TakeWord(ref text) is { } option; j++)
                {
                    if (!option.StartsWith('-')) return name;
                    if (option == "--command" || !option.StartsWith("--", StringComparison.Ordinal) && option.Contains('c'))
                        return TakeWord(ref text) is { } script ? Extract(script.AsSpan(), depth + 1) : null;
                    if (!option.StartsWith("--", StringComparison.Ordinal) && option.EndsWith('o') &&
                        TakeWord(ref text) is not ("pipefail" or "errexit" or "nounset")) return null;
                }
            }
            return stem is "command_execution" or "exec_command" or "shell_command" ? null : name;
        }
        return null;
    }

    private static bool CrossesLine(ReadOnlySpan<char> text, ReadOnlySpan<char> trimmed) =>
        text[..(text.Length - trimmed.Length)].ContainsAny('\r', '\n');

    private enum Redirect { None, Consumed, Invalid }

    // Only skip a single literal target. Unsupported or multiline grammar stays generic.
    private static Redirect TakeRedirect(ref ReadOnlySpan<char> text)
    {
        var start = 0;
        while (start < text.Length && char.IsAsciiDigit(text[start])) start++;
        if (start == text.Length || text[start] is not ('<' or '>')) return Redirect.None;
        var end = start + 1;
        while (end < text.Length && text[end] == text[start]) end++;
        if (text[start] == '>' ? end - start > 2 : end - start is not (1 or 3))
            return Redirect.Invalid;
        while (end < text.Length && text[end] is ' ' or '\t') end++;
        var rest = text[end..];
        if (TakeWord(ref rest, redirectTarget: true) is null) return Redirect.Invalid;
        text = rest;
        return Redirect.Consumed;
    }

    private static string? TakeWord(ref ReadOnlySpan<char> text, bool redirectTarget = false)
    {
        if (!redirectTarget) text = text.TrimStart();
        if (text.IsEmpty
            || (redirectTarget && char.IsWhiteSpace(text[0])) || text[0] is '#' or '&' or '|' or ';' or '<' or '>' or '(' or ')' or '$') return null;
        var word = new System.Text.StringBuilder();
        char quote = '\0';
        var i = 0;
        for (; i < text.Length; i++)
        {
            var current = text[i];
            if (quote == '\0' && (char.IsWhiteSpace(current) || current is '&' or '|' or ';' or '<' or '>'))
                break;
            if (redirectTarget && (current is '\r' or '\n' || quote != '\'' &&
                (current is '$' or '`' || quote == '\0' && (current is '(' or ')' or '~' or '*' or '?' or '[' or '{' or '}'))))
                return null;
            if (current is '\'' or '"')
            {
                if (quote == '\0') { quote = current; continue; }
                if (quote == current) { quote = '\0'; continue; }
            }
            if (current == '\\' && quote != '\'' && i + 1 < text.Length &&
                ((char.IsWhiteSpace(text[i + 1]) && (!redirectTarget || text[i + 1] is ' ' or '\t')) || text[i + 1] is '"' or '\''))
                current = text[++i];
            word.Append(current);
        }
        if (quote != '\0' || (word.Length == 0 && !redirectTarget)) return null;
        text = text[i..];
        return word.ToString();
    }
}
