using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Tokenizes data for an argument vector. It never performs shell expansion or starts a process.</summary>
public static class CliArguments
{
    public static string[] Tokenize(string? input)
    {
        if (string.IsNullOrEmpty(input)) return [];
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var started = false;

        for (var index = 0; index < input.Length; index++)
        {
            var ch = input[index];
            if (ch == '\0') throw new FormatException("NUL is not allowed in launch arguments.");
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else if (quote == '"' && ch == '\\' && index + 1 < input.Length && input[index + 1] is '"' or '\\' or '$' or '`')
                    current.Append(input[++index]);
                else current.Append(ch);
                continue;
            }

            if (ch is ' ' or '\t' or '\r' or '\n' or '\f' or '\v')
            {
                if (started) tokens.Add(current.ToString());
                current.Clear();
                started = false;
                continue;
            }

            started = true;
            if (ch is '\'' or '"') quote = ch;
            else if (ch == '\\' && index + 1 < input.Length &&
                (input[index + 1] is '\'' or '"' || IsJavaScriptWhitespace(input[index + 1])))
                current.Append(input[++index]);
            else current.Append(ch);
        }

        // Unlike T3's permissive tokenizer, a malformed stored provider setting
        // has always failed closed before starting a process.
        if (quote != '\0') throw new FormatException("Unclosed quote in launch arguments.");
        if (started) tokens.Add(current.ToString());
        return tokens.ToArray();
    }

    private static bool IsJavaScriptWhitespace(char value) =>
        value is ' ' or '\t' or '\r' or '\n' or '\f' or '\v' or '\u00A0' or '\u1680' or
            >= '\u2000' and <= '\u200A' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF';

}
