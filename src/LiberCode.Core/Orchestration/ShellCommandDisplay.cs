namespace LiberCode.Core.Orchestration;

/// <summary>Presentation only; never evaluates a shell command or exposes a newly decoded payload.</summary>
public static class ShellCommandDisplay
{
    public static string ForWorkLog(string command)
    {
        // Recognize only the supported literal Bash option envelope. Keep the
        // exact original whenever tokenization or expansion would be needed.
        if (command.Length > 8192) return command;
        if (TryLiteralWindowsBody(command.AsSpan(), out var windowsBody)) return windowsBody.ToString();
        const string loginZsh = "/bin/zsh -lc ";
        if (command.StartsWith(loginZsh, StringComparison.Ordinal))
        {
            var quotedZsh = command.AsSpan(loginZsh.Length);
            if (quotedZsh.Length < 3 || quotedZsh[0] != '\'' || quotedZsh[^1] != '\'') return command;
            var literal = quotedZsh[1..^1];
            if (literal.IndexOf("[REDACTED_SECRET]".AsSpan(), StringComparison.Ordinal) < 0) return command;
            foreach (var ch in literal)
                if (ch is '\'' || char.IsControl(ch) || char.IsSurrogate(ch) || char.GetUnicodeCategory(ch) is
                    System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                    System.Globalization.UnicodeCategory.ParagraphSeparator) return command;
            // Show the literal redacted record, never decode an escape or run it.
            return literal.ToString();
        }
        const string envelope = "bash -eo pipefail -c ";
        if (!command.StartsWith(envelope, StringComparison.Ordinal))
            return command;
        var quoted = command.AsSpan(envelope.Length);
        if (quoted.Length < 3 || quoted[0] != '"' || quoted[^1] != '"') return command;
        var body = quoted[1..^1];
        foreach (var ch in body)
            if (ch is '"' or '\\' or '$' or '`' or '!' || char.IsControl(ch))
                return command;
        return body.Trim().IsEmpty ? command : body.ToString();
    }

    private static bool TryLiteralWindowsBody(ReadOnlySpan<char> command, out ReadOnlySpan<char> body)
    {
        body = default;
        var separator = command.IndexOfAny(' ', '\t');
        if (!command.IsEmpty && command[0] == '"')
        {
            var closing = command[1..].IndexOf('"') + 1;
            if (closing < 4 || closing + 1 >= command.Length ||
                command[closing + 1] is not (' ' or '\t')) return false;
            var rooted = command[1..closing];
            if (!char.IsAsciiLetter(rooted[0]) || rooted[1] != ':' || rooted[2] != '\\' ||
                !IsLiteralDrivePath(rooted[3..])) return false;
            separator = closing + 1;
        }
        if (separator <= 0) return false;

        var program = command[..separator];
        if (program[0] == '"')
        {
            program = program[1..^1];
            program = program[(program.LastIndexOf('\\') + 1)..];
        }
        var powerShell = program.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
                         program.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase);
        if (!powerShell && !program.Equals("cmd", StringComparison.OrdinalIgnoreCase) &&
            !program.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)) return false;

        var remaining = SkipHorizontalSpace(command[separator..]);
        var argEnd = remaining.IndexOfAny(' ', '\t');
        if (argEnd < 0 || !remaining[..argEnd].Equals(powerShell ? "-Command" : "/c",
                                                     StringComparison.OrdinalIgnoreCase)) return false;
        var quoted = SkipHorizontalSpace(remaining[argEnd..]);
        if (quoted.Length < 3 || quoted[0] != '"' || quoted[^1] != '"') return false;
        var literal = quoted[1..^1];
        var singleQuoteOpen = false;
        foreach (var ch in literal)
        {
            if (ch is '"' or '\\' or '$' or '\u0060' or '%' or '!' or '^' or '&' or '|' or ';' or '<' or '>' ||
                char.IsControl(ch) || char.IsSurrogate(ch) || char.GetUnicodeCategory(ch) is
                System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
                System.Globalization.UnicodeCategory.ParagraphSeparator) return false;
            if (powerShell && ch == '\'') singleQuoteOpen = !singleQuoteOpen;
        }

        if (singleQuoteOpen || literal.Trim().IsEmpty ||
            literal.Trim().Equals("-", StringComparison.Ordinal)) return false;
        body = literal;
        return true;
    }

    private static ReadOnlySpan<char> SkipHorizontalSpace(ReadOnlySpan<char> text)
    {
        var count = 0;
        while (count < text.Length && text[count] is ' ' or '\t') count++;
        return text[count..];
    }

    private static bool IsLiteralDrivePath(ReadOnlySpan<char> path)
    {
        foreach (var segment in path.Split('\\'))
        {
            var part = path[segment];
            if (part.IsEmpty || part[0] == ' ' || part[^1] is ' ' or '.') return false;
            foreach (var ch in part)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-' or ' ' or '(' or ')'))
                    return false;
        }
        return true;
    }
}
