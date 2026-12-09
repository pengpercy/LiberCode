using System.Text.RegularExpressions;

namespace LiberCode.Core.Projects;

/// <summary>Decodes clipboard text, not a path admission decision or filesystem access.</summary>
public static partial class WorkspaceFolderPaste
{
    public static string? FullPath(string paste)
    {
        if (paste.Length is 0 or > 32768 || paste.Any(char.IsControl)) return null;
        var text = paste.Trim();
        if (text.Length < 2) return null;
        if (SingleQuoted().Match(text) is { Success: true } single)
            text = single.Groups[1].Value.Replace(@"'\''", "'", StringComparison.Ordinal);
        else if (DoubleQuoted().Match(text) is { Success: true } quoted)
        {
            text = quoted.Groups[1].Value;
            if (!IsDrive(text)) text = DoubleEscape().Replace(text, "$1");
        }
        else if (!IsDrive(text)) text = ShellEscape().Replace(text, "$1");
        if (IsNetwork(text) || text.Contains("://", StringComparison.Ordinal)) return null;
        return IsDrive(text) || text.StartsWith('/') || text.StartsWith("~/", StringComparison.Ordinal) ? text : null;
    }

    public static bool IsNetwork(string value) => value.Length >= 2 && IsSeparator(value[0]) && IsSeparator(value[1]);
    private static bool IsDrive(string value) => value.Length >= 3 && char.IsAsciiLetter(value[0]) &&
        value[1] == ':' && IsSeparator(value[2]);
    private static bool IsSeparator(char value) => value is '/' or '\\';

    [GeneratedRegex("""^'((?:[^']|'\\'')+)'$""", RegexOptions.CultureInvariant, 250)]
    private static partial Regex SingleQuoted();

    [GeneratedRegex("""^"([^"]+)"$""", RegexOptions.CultureInvariant, 250)]
    private static partial Regex DoubleQuoted();

    [GeneratedRegex("""\\(["\\$`])""", RegexOptions.CultureInvariant)]
    private static partial Regex DoubleEscape();

    [GeneratedRegex("""\\([\s'"\\()[\]{}<>|&;$`!*?#~^=])""", RegexOptions.CultureInvariant)]
    private static partial Regex ShellEscape();
}
