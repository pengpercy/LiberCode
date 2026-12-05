namespace LiberCode.Core.Orchestration;

/// <summary>Projects a sent prompt into a bubble without changing its transcript, recall or provider text.</summary>
public static class UserMessagePresentation
{
    public static string WithoutTrailingBlankLines(string text)
    {
        // Only remove the suffix beginning at a line break followed by whitespace.
        // Keep indentation, embedded blank lines, and spaces on the last content line.
        var lastContent = text.AsSpan().TrimEnd().Length;
        for (var index = lastContent; index < text.Length; index++)
            if (text[index] is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
                return lastContent == 0 ? "" : text[..index];
        return text;
    }
}
