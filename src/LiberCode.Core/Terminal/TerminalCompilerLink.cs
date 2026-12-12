using System.Globalization;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Terminal;

/// <summary>Source locations in terminal text, without any launch or file authority.</summary>
public sealed partial record TerminalCompilerLink(string Path, int Line, int? Column, int Start, int End)
{
    // The line number belongs to the frame, but only the quoted filename
    // is a hit target. Do not scan inside a malformed frame for a second link.
    public bool IsPythonTraceback { get; private init; }

    [GeneratedRegex("""^[ \t]*File "(?<path>(?:[A-Za-z]:[\\/]|[\\/]|\.[\\/])?[\p{L}\p{N}_@.\[\]()-][\p{L}\p{N}_@.\[\]() -]*(?:[\\/][\p{L}\p{N}_@.\[\]()-][\p{L}\p{N}_@.\[\]() -]*)*\.py[wi]?)", line (?<line>[0-9]{1,9})(?:, in [^"\x00-\x1f\x7f]+)?[ \t]*\z""",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex PythonFrame();

    // The final field separator in "./main.go:10:5: undefined: x" is
    // not part of the clickable region or the position.
    [GeneratedRegex(@"(?<![^\s(])(?<path>(?:\./)?[\p{L}\p{N}_@.\[\]-]+(?:/[\p{L}\p{N}_@.\[\]-]+)*):(?<line>[0-9]{1,9})(?::(?<column>[0-9]{1,9}))?(?=:(?:\s|$)|\s|\)|$)",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex DiagnosticLocations();

    // A Windows diagnostic with spaces is only recognized as a complete
    // MSBuild row (including its optional numeric build-node prefix). Never
    // re-interpret a whitespace-delimited suffix of a foreign path.
    [GeneratedRegex("""^[ \t]*(?:[0-9]{1,6}>[ \t]*)?(?<link>(?<path>(?:[A-Za-z]:[\\/]|\.[\\/])?[\p{L}\p{N}_@.\[\]-][\p{L}\p{N}_@.\[\] -]*(?:[\\/][\p{L}\p{N}_@.\[\]-][\p{L}\p{N}_@.\[\] -]*)*)(?:\((?<line>[0-9]{1,9})(?:,[ \t]*(?<column>[0-9]{1,9}))?\)|:(?<line>[0-9]{1,9})(?::(?<column>[0-9]{1,9}))?))(?=:(?:[ \t]|$)|[ \t]|$)""",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsDiagnosticRow();

    [GeneratedRegex(@"[A-Za-z]:[\\/]", RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsAbsolutePrefix();

    private static bool InvalidWindowsPath(string path)
    {
        var body = path.Length > 1 && path[1] == ':' ? path[3..]
            : path.StartsWith(@".\", StringComparison.Ordinal) || path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
        return body.Split('\\', '/').Any(part =>
        {
            if (part.Length == 0 || part is "." or ".." || part[^1] is ' ' or '.') return true;
            var reserved = part.Split('.', 2)[0].TrimEnd(' ', '.').ToUpperInvariant();
            return reserved is "CON" or "PRN" or "AUX" or "NUL" ||
                reserved.Length == 4 && reserved[3] is (>= '1' and <= '9') or '¹' or '²' or '³' &&
                (reserved.StartsWith("COM", StringComparison.Ordinal) || reserved.StartsWith("LPT", StringComparison.Ordinal));
        });
    }

    private static TerminalCompilerLink? ReadMatch(Match match, Group region, int character, bool windows)
    {
        if (character < region.Index || character >= region.Index + region.Length) return null;
        var path = match.Groups["path"].Value;
        if ((windows ? InvalidWindowsPath(path) : path.Split('/').Skip(path.StartsWith("./", StringComparison.Ordinal) ? 1 : 0)
                .Any(component => component is "." or "..")) ||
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
        return new(path, line, column, region.Index, region.Index + region.Length);
    }

    public static TerminalCompilerLink? At(string text, int character) =>
        At(text, character, OperatingSystem.IsWindows());

    internal static TerminalCompilerLink? At(string text, int character, bool windows)
    {
        if (text.Length is 0 or > 8192 || (uint)character >= (uint)text.Length) return null;
        try
        {
            if (text.AsSpan().TrimStart().StartsWith("File \"", StringComparison.Ordinal))
            {
                var frame = PythonFrame().Match(text);
                if (!frame.Success) return null;
                var path = frame.Groups["path"];
                if (!windows && (path.ValueSpan.Contains('\\') || path.ValueSpan.Contains(':'))) return null;
                return ReadMatch(frame, path, character, windows) is { } location
                    ? location with { IsPythonTraceback = true } : null;
            }
            if (windows)
            {
                var row = WindowsDiagnosticRow().Match(text);
                if (row.Success) return ReadMatch(row, row.Groups["link"], character, windows: true);
                if (text.Contains('\\') || text.Contains("//", StringComparison.Ordinal) || WindowsAbsolutePrefix().IsMatch(text))
                    return null;
            }

            foreach (Match match in DiagnosticLocations().Matches(text))
            {
                if (character >= match.Index && character < match.Index + match.Length)
                    return ReadMatch(match, match, character, windows);
            }
        }
        catch (RegexMatchTimeoutException) { }
        return null;
    }
}
