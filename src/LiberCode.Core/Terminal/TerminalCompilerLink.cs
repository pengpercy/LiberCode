using System.Globalization;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Terminal;

/// <summary>Source locations in terminal text, without any launch or file authority.</summary>
public sealed partial record TerminalCompilerLink(string Path, int Line, int? Column, int Start, int End)
{
    // The final field separator in "./main.go:10:5: undefined: x" is
    // not part of the clickable region or the position.
    [GeneratedRegex(@"(?<![^\s(])(?<path>(?:\./)?[\p{L}\p{N}_@.\[\]-]+(?:/[\p{L}\p{N}_@.\[\]-]+)*):(?<line>[0-9]{1,9})(?::(?<column>[0-9]{1,9}))?(?=:(?:\s|$)|\s|\)|$)",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex DiagnosticLocations();

    public static TerminalCompilerLink? At(string text, int character)
    {
        if (text.Length is 0 or > 8192 || (uint)character >= (uint)text.Length) return null;
        try
        {
            foreach (Match match in DiagnosticLocations().Matches(text))
            {
                if (character < match.Index || character >= match.Index + match.Length) continue;
                var path = match.Groups["path"].Value;
                if (path.Split('/').Skip(path.StartsWith("./", StringComparison.Ordinal) ? 1 : 0)
                    .Any(component => component is "." or "..") ||
                    !int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var line) ||
                    line <= 0) return null;
                var columnValue = match.Groups["column"];
                int? column = null;
                if (columnValue.Success)
                {
                    if (!int.TryParse(columnValue.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                        return null;
                    column = value;
                }
                return new(path, line, column, match.Index, match.Index + match.Length);
            }
        }
        catch (RegexMatchTimeoutException) { }
        return null;
    }
}
