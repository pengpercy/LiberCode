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
            var rawWord = text;
            if (TakeWord(ref text) is not { } word) return null;
            rawWord = rawWord[..(rawWord.Length - text.Length)];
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
            // A bare PowerShell stdin-only launch supplies no program in the
            // stored command text. Keep its full text but use the generic label.
            if (rawWord.SequenceEqual(name.AsSpan()) &&
                (stem.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
                 stem.Equals("powershell", StringComparison.OrdinalIgnoreCase)) &&
                IsLiteralPowerShellStdin(text))
                return null;
            // Only known literal process-launch envelopes are presentation
            // hints. Preserve the existing wrapper name for uncertain syntax.
            if (word == "timeout" && rawWord.SequenceEqual("timeout"))
                return LiteralTimeoutProgram(text, depth) ?? name;
            if (word == "script" && rawWord.SequenceEqual("script"))
                return LiteralScriptProgram(text, depth) ?? name;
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

    private static bool IsLiteralPowerShellStdin(ReadOnlySpan<char> tail)
    {
        var option = TakeLiteralToken(ref tail);
        if (string.Equals(option, "-NoProfile", StringComparison.OrdinalIgnoreCase))
            option = TakeLiteralToken(ref tail);
        return (string.Equals(option, "-Command", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(option, "-c", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(option, "-File", StringComparison.OrdinalIgnoreCase)) &&
            TakeLiteralToken(ref tail) == "-" && tail.Trim(" \t").IsEmpty;
    }

    private static string? LiteralTimeoutProgram(ReadOnlySpan<char> tail, int depth)
    {
        if (TakeLiteralToken(ref tail) is not { } duration || !IsLiteralDuration(duration.AsSpan()) ||
            !IsLiteralCommand(tail)) return null;
        return Extract(tail, depth + 1);
    }

    private static bool IsLiteralDuration(ReadOnlySpan<char> duration)
    {
        if (!duration.IsEmpty && duration[^1] is 's' or 'm' or 'h' or 'd') duration = duration[..^1];
        if (duration.Length is 0 or > 9) return false;
        var nonzero = false;
        foreach (var ch in duration)
        {
            if (!char.IsAsciiDigit(ch)) return false;
            nonzero |= ch != '0';
        }
        return nonzero;
    }

    private static string? LiteralScriptProgram(ReadOnlySpan<char> tail, int depth)
    {
        var flag = TakeLiteralToken(ref tail);
        if (flag == "-q")
        {
            if (TakeLiteralToken(ref tail) != "-a" || TakeLiteralToken(ref tail) != "/dev/null" ||
                !IsLiteralCommand(tail)) return null;
            return Extract(tail, depth + 1);
        }
        if (flag != "-qec") return null;

        var quoted = tail.TrimStart(" \t");
        if (quoted.Length < 3 || quoted[0] is not ('\'' or '"')) return null;
        var closing = quoted[1..].IndexOf(quoted[0]) + 1;
        if (closing <= 1 || closing + 1 >= quoted.Length || quoted[closing + 1] is not (' ' or '\t'))
            return null;
        var body = quoted[1..closing];
        var rest = quoted[(closing + 1)..];
        if (TakeLiteralToken(ref rest) != "/dev/null" || !rest.Trim(" \t").IsEmpty ||
            !IsLiteralScriptBody(body)) return null;
        return Extract(body, depth + 1);
    }

    private static bool IsLiteralScriptBody(ReadOnlySpan<char> body)
    {
        var separator = body.IndexOf("&&", StringComparison.Ordinal);
        if (separator < 0) return IsLiteralCommand(body);
        var setup = body[..separator].Trim(" \t");
        if (setup.Length < 4 || !setup.StartsWith("cd", StringComparison.Ordinal) || setup[2] is not (' ' or '\t'))
            return false;
        var directory = setup[2..].Trim(" \t");
        return !directory.IsEmpty && directory[0] != '-' && directory.IndexOfAny(' ', '\t') < 0 &&
            IsLiteralCommand(directory) && IsLiteralCommand(body[(separator + 2)..]);
    }

    // Bounded lexical whitelist; no quote interpretation, variable expansion,
    // line continuation, globbing, redirection or additional shell operators.
    private static bool IsLiteralCommand(ReadOnlySpan<char> tail)
    {
        if (tail.Trim(" \t").IsEmpty) return false;
        foreach (var ch in tail)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '\t' or '/' or '.' or '_' or '-' or '+'))
                return false;
        return true;
    }

    private static string? TakeLiteralToken(ref ReadOnlySpan<char> text)
    {
        var rest = text.TrimStart(" \t");
        if (rest.IsEmpty) return null;
        var end = rest.IndexOfAny(' ', '\t');
        if (end < 0) end = rest.Length;
        text = rest[end..];
        return rest[..end].ToString();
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
