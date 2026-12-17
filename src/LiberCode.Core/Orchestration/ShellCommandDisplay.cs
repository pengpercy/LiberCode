namespace LiberCode.Core.Orchestration;

/// <summary>Presentation only; never evaluates a shell command or exposes a newly decoded payload.</summary>
public static class ShellCommandDisplay
{
    public static string ForWorkLog(string command)
    {
        // Recognize only the supported literal Bash option envelope. Keep the
        // exact original whenever tokenization or expansion would be needed.
        const string envelope = "bash -eo pipefail -c ";
        if (command.Length > 8192 || !command.StartsWith(envelope, StringComparison.Ordinal))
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
