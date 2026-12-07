using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

public enum ShellCommandTokenKind { Plain, Command, Keyword, Option, String, Variable, Operator, Comment, Number }
public sealed record ShellCommandToken(string Text, ShellCommandTokenKind Kind);

/// <summary>Bounded display lexing only. It never expands variables, unwraps scripts or evaluates a command.</summary>
public static class ShellCommandHighlight
{
    public const int MaximumTokens = 2_000;
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "case", "in", "esac", "while", "until", "for", "do", "done",
        "function", "select", "foreach", "switch", "break", "continue", "return", "exit", "try", "catch", "finally",
    };

    public static IReadOnlyList<ShellCommandToken> Tokenize(string? source) => Tokenize(source, escapeControls: true);

    internal static IReadOnlyList<ShellCommandToken> Tokenize(string? source, bool escapeControls)
    {
        if (string.IsNullOrEmpty(source)) return [];
        var text = escapeControls ? WithVisibleControls(source) : source;
        var result = new List<ShellCommandToken>();
        var command = true;
        for (var i = 0; i < text.Length;)
        {
            if (result.Count >= MaximumTokens)
            {
                result.Add(new(text[i..], ShellCommandTokenKind.Plain));
                break;
            }

            var start = i;
            var first = text[i++];
            ShellCommandTokenKind kind;
            if (char.IsWhiteSpace(first))
            {
                if (first is '\n' or '\r') command = true;
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    if (text[i] is '\n' or '\r') command = true;
                    i++;
                }
                kind = ShellCommandTokenKind.Plain;
            }
            else if (first == '#')
            {
                while (i < text.Length && text[i] is not ('\n' or '\r')) i++;
                kind = ShellCommandTokenKind.Comment;
            }
            else if (first is '\'' or '"')
            {
                while (i < text.Length)
                {
                    var next = text[i++];
                    if (next == first) break;
                    if (first == '"' && next is '\\' or '`' && i < text.Length) i++;
                }
                kind = ShellCommandTokenKind.String;
                command = false;
            }
            else if (first == '$')
            {
                if (i < text.Length && text[i] == '{')
                {
                    i++;
                    while (i < text.Length && text[i] is not ('}' or '\n' or '\r')) i++;
                    if (i < text.Length && text[i] == '}') i++;
                }
                else if (i < text.Length && text[i] is '?' or '#' or '$' or '@' or '*' or '!')
                    i++;
                else
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or ':')) i++;
                kind = ShellCommandTokenKind.Variable;
                command = false;
            }
            else if (IsOperator(first))
            {
                if (i < text.Length && text[i] == first && first is '|' or '&' or '<' or '>' or ';' or '=') i++;
                else if (first == '>' && i < text.Length && text[i] == '&') i++;
                kind = ShellCommandTokenKind.Operator;
                if (first is '|' or '&' or ';' or '(' or '{') command = true;
            }
            else
            {
                if (first is '\\' or '`' && i < text.Length) i++;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsOperator(text[i]) && text[i] is not ('\'' or '"' or '$'))
                {
                    if (text[i++] is '\\' or '`' && i < text.Length) i++;
                }
                var word = text.AsSpan(start, i - start);
                if (command && Keywords.Contains(word.ToString()))
                    kind = ShellCommandTokenKind.Keyword;
                else
                {
                    kind = first == '-' && word.Length > 1 && (char.IsLetter(word[1]) || word[1] == '-')
                        ? ShellCommandTokenKind.Option
                        : IsNumber(word) ? ShellCommandTokenKind.Number
                        : command ? ShellCommandTokenKind.Command : ShellCommandTokenKind.Plain;
                    command = false;
                }
            }
            result.Add(new(text[start..i], kind));
        }
        return result.AsReadOnly();
    }

    private static bool IsOperator(char value) => value is '|' or '&' or ';' or '<' or '>' or '=' or '(' or ')' or '{' or '}';
    private static bool IsNumber(ReadOnlySpan<char> value) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ||
        value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        ulong.TryParse(value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);

    private static string WithVisibleControls(string text)
    {
        if (!text.Any(NeedsMarker)) return text;
        var result = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!NeedsMarker(ch)) result.Append(ch);
            else if (ch is < ' ') result.Append((char)('\u2400' + ch));
            else if (ch == '\u007f') result.Append('\u2421');
            else result.Append($"⟦U+{(int)ch:X4}⟧");
        }
        return result.ToString();

        static bool NeedsMarker(char ch) => ch is not ('\r' or '\n' or '\t') &&
            (char.IsControl(ch) || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');
    }
}
