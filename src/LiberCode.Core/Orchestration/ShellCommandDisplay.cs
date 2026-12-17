namespace LiberCode.Core.Orchestration;

/// <summary>Presentation only; never evaluates a shell command or exposes a newly decoded payload.</summary>
public static class ShellCommandDisplay
{
    public static string ForWorkLog(string command)
    {
        // Recognize only the supported literal Bash option envelope. Keep the
        // exact original whenever tokenization or expansion would be needed.
        if (command.Length > 8192) return command;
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
}
