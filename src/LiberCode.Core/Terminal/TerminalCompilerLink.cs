using System.Globalization;
using System.Text.RegularExpressions;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Terminal;

/// <summary>Source locations in terminal text, without any launch or file authority.</summary>
public sealed partial record TerminalCompilerLink(string Path, int? Line, int? Column, int Start, int End)
{
    private const int MaximumRowLength = 8192;

    // A complete ordinary Linux checkout-relative display row, never a
    // generic filename embedded in prose. Rendering alone grants no access.
    public bool IsStandaloneRelativeFile { get; private init; }
    private const string EnoentQuotedLead = "{\"msg\":\"ENOENT: no such file, open '";
    private const string EnoentQuotedTail = "'\"}";
    public bool IsUnixQuotedEnoent { get; private init; }

    private static TerminalCompilerLink? QuotedEnoent(string text, int first, int character)
    {
        var start = first + EnoentQuotedLead.Length;
        var row = text.AsSpan().TrimEnd(" \t");
        if (!row.EndsWith(EnoentQuotedTail, StringComparison.Ordinal)) return null;
        var end = row.Length - EnoentQuotedTail.Length;
        if (end - start is < 2 or > 1024 || character < start || character >= end) return null;
        var path = row[start..end];
        if (path[0] != '/' || path[^1] == '/') return null;
        foreach (var value in path)
            if (char.IsControl(value) || value is '\\' or ':' or '\'' or '"' or '`' or '\uFFFD') return null;
        foreach (var component in path[1..].ToString().Split('/'))
            if (component is "" or "." or ".." || component.Trim().Length == 0) return null;
        // Discover the original lexical span, then admit only this typed
        // diagnostic. Other lexical candidates never acquire click authority.
        return TerminalQuotedPathDiscovery.Scan(text).Any(candidate =>
            candidate.Quoted && candidate.Start == start && candidate.End == end)
                ? new(path.ToString(), null, null, start, end) { IsUnixQuotedEnoent = true }
                : null;
    }

    // The complete grep token can itself be an ordinary Unix filename; only an
    // activation within the shorter location span may fall back to its line.
    public TerminalCompilerLink? Fallback { get; private init; }
    public bool IsGrepToken { get; private init; }

    [GeneratedRegex(@"(?<!\S)(?<literal>(?<location>(?<path>\./(?:[\p{L}\p{N}_@.\[\]-]+/)*[\p{L}\p{N}_@.\[\]-]+\.[\p{L}\p{N}]+):(?<line>[0-9]{1,9})):[A-Za-z_$][A-Za-z0-9_$-]{0,127})(?=\s|$)",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex GrepTokens();

    // The line number belongs to the frame, but only the quoted filename
    // is a hit target. Do not scan inside a malformed frame for a second link.
    public bool IsPythonTraceback { get; private init; }

    [GeneratedRegex("""^[ \t]*File "(?<path>(?:[A-Za-z]:[\\/]|[\\/]|\.[\\/])?[\p{L}\p{N}_@.\[\]()-][\p{L}\p{N}_@.\[\]() -]*(?:[\\/][\p{L}\p{N}_@.\[\]()-][\p{L}\p{N}_@.\[\]() -]*)*\.py[wi]?)", line (?<line>[0-9]{1,9})(?:, in [^"\x00-\x1f\x7f]+)?[ \t]*\z""",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex PythonFrame();

    // A narrow Unix stack frame, not a generic URI. Decode spaces only after
    // validating the complete row and measuring its original terminal span.
    public bool IsNodeEsmFrame { get; private init; }

    [GeneratedRegex(@"^[ \t]*at[ \t]+(?:async[ \t]+)?[A-Za-z_$][A-Za-z0-9_$.]{0,127}[ \t]+\((?<link>file://(?<path>/(?:[A-Za-z0-9._@+/-]|%20)+\.mjs)(?:#v[0-9]{1,9})?:(?<line>[0-9]{1,9}):(?<column>[0-9]{1,9}))\)[ \t]*\z",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex NodeEsmFrame();

    // Only a complete stack frame with an encoded local drive path. Keep
    // its printed cells; do not parse, resolve or open a general file URI.
    [GeneratedRegex(@"^[ 	]*at[ 	]+(?:async[ 	]+)?[A-Za-z_$][A-Za-z0-9_$.]{0,127}[ 	]+\((?<link>file:///(?<path>[A-Za-z]%3[Aa]/(?:[A-Za-z0-9._@+/-]|%20)+\.mjs):(?<line>[0-9]{1,9}):(?<column>[0-9]{1,9}))\)[ 	]*\z",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsNodeEsmFrame();

    private static TerminalCompilerLink? ReadWindowsNodeEsmFrame(string text, int character)
    {
        var frame = WindowsNodeEsmFrame().Match(text);
        if (!frame.Success || ReadMatch(frame, frame.Groups["link"], character, windows: true) is not { } node)
            return null;

        // The anchored grammar proved the drive and each accepted escape.
        // Decode exactly once; keep the link offsets in printed coordinates.
        var path = node.Path[..1] + ":" + node.Path[4..].Replace("%20", " ", StringComparison.Ordinal);
        return !InvalidWindowsPath(path) ? node with { Path = path, IsNodeEsmFrame = true } : null;
    }

    // The final field separator in "./main.go:10:5: undefined: x" is
    // not part of the clickable region or the position.
    [GeneratedRegex(@"(?<![^\s(])(?<path>(?:\./)?[\p{L}\p{N}_@.\[\]-]+(?:/[\p{L}\p{N}_@.\[\]-]+)*):(?<line>[0-9]{1,9})(?::(?<column>[0-9]{1,9}))?(?=:(?:\s|$)|\.(?:\s|$)|\s|\)|$)",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex DiagnosticLocations();

    // Require a compiler severity and code, not just path(line,column):. Anchor
    // at the physical row so a suffix of an absolute path or URL cannot
    // become a local link; AtCell also checks for a previous wrapped row.
    [GeneratedRegex(@"^(?<path>(?:\./)?(?:[\p{L}\p{N}_@.\[\]-]+/)*[\p{L}\p{N}_@.\[\]-]+\.[\p{L}\p{N}]+)\((?<line>[0-9]{1,9}),[ \t]*(?<column>[0-9]{1,9})\)(?=:[ \t]+(?:error|warning)[ \t]+(?:TS[0-9]{4,5}|CS[0-9]{4})(?::[ \t]|:?[ \t]*$))",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex UnixParenthesizedLocation();

    // A Windows diagnostic with spaces is only recognized as a complete
    // MSBuild row (including its optional numeric build-node prefix). Never
    // re-interpret a whitespace-delimited suffix of a foreign path.
    [GeneratedRegex("""^[ \t]*(?:[0-9]{1,6}>[ \t]*)?(?<link>(?<path>(?:[A-Za-z]:[\\/]|\.[\\/])?[\p{L}\p{N}_@.\[\]-][\p{L}\p{N}_@.\[\] -]*(?:[\\/][\p{L}\p{N}_@.\[\]-][\p{L}\p{N}_@.\[\] -]*)*)(?:\((?<line>[0-9]{1,9})(?:,[ \t]*(?<column>[0-9]{1,9}))?\)|:(?<line>[0-9]{1,9})(?::(?<column>[0-9]{1,9}))?))(?=:(?:[ \t]|$)|[ \t]|$)""",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsDiagnosticRow();

    [GeneratedRegex(@"[A-Za-z]:[\\/]", RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsAbsolutePrefix();

    // Treat only this complete diagnostic sentence as a relative link with
    // prose around it. Ordinary paths with spaces keep the broad grammar.
    [GeneratedRegex(@"^see (?<link>(?<path>(?:[\p{L}\p{N}_@.\[\]-]+/)*[\p{L}\p{N}_@.\[\]-]+\.[\p{L}\p{N}]+):(?<line>[0-9]{1,9}):(?<column>[0-9]{1,9})) for details[ \t]*\z",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsRelativeSeeDiagnostic();

    // Only explicit, row-leading prose can introduce an embedded diagnostic.
    // An arbitrary space could be part of the first directory name instead.
    [GeneratedRegex(@"^[ \t]*(?:(?:error at|warning in)[ \t]+|see[ \t]+(?=[A-Za-z]:))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 50)]
    private static partial Regex WindowsDiagnosticLeadIn();

    private static int? EmbeddedWindowsStart(string text)
    {
        var lead = WindowsDiagnosticLeadIn().Match(text);
        if (!lead.Success) return null;
        var rest = text.AsSpan(lead.Length);
        var drive = rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':';
        var colon = rest.IndexOf(':');
        return drive || colon > 0 && rest[..colon].Contains('\\') ? lead.Length : null;
    }

    private const string QuotedLead = "see \"";

    private static TerminalCompilerLink? QuotedDiagnostic(string text, int start, int character, bool windows)
    {
        // Bound the existing space-aware grammar to the entire quotation.
        // Do not retry an inner word as an independent path on any failure.
        var body = text.AsSpan(start).TrimEnd();
        if (body.EndsWith(".", StringComparison.Ordinal)) body = body[..^1];
        if (body.Length < 2 || body[^1] != '"') return null;
        return ReadQuotedPath(text, start, body.Length - 1, character, windows, requireColumn: true);
    }

    private static TerminalCompilerLink? ReadQuotedPath(string text, int start, int length, int character,
        bool windows, bool requireColumn)
    {
        var match = WindowsDiagnosticRow().Match(text, start, length);
        var link = match.Groups["link"];
        if (!match.Success || link.Index != start || link.Length != length ||
            (requireColumn && !match.Groups["column"].Success) || text[match.Groups["line"].Index - 1] != ':') return null;
        var path = match.Groups["path"].ValueSpan;
        if (!path.Contains(' ') || !windows && (path.Contains('\\') || path.Contains(':') ||
            InvalidWindowsPath(match.Groups["path"].Value))) return null;
        var file = path[(path.LastIndexOfAny('/', '\\') + 1)..];
        var dot = file.LastIndexOf('.');
        if (dot <= 0 || dot == file.Length - 1 || file[(dot + 1)..].Contains(' ')) return null;
        return ReadMatch(match, link, character, windows);
    }

    [GeneratedRegex(@"\A(?:[\p{L}\p{N}_@.\[\]-]+/)+[\p{L}\p{N}_@.\[\]-]+\.[\p{L}\p{N}]+\z",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex RelativeSourceFile();

    // An unnumbered filename is not generally a diagnostic. Only admit a
    // complete list: a quoted source location at column zero, one to four
    // explicit web references, and a directory-qualified relative file.
    // URLs are lexical separators, never local hit targets or launch requests.
    private static TerminalCompilerLink? MixedSourceList(string text, int character, bool windows)
    {
        var close = text.IndexOf('"', 1);
        if (close < 2 || close + 1 >= text.Length || text[close + 1] != ' ' ||
            ReadQuotedPath(text, 1, close - 1, 1, windows, requireColumn: false) is not { } first ||
            first.Path.AsSpan().IndexOfAny('/', '\\') < 0) return null;

        var tail = text.AsSpan(close + 1);
        Span<Range> fields = stackalloc Range[6];
        var count = tail.Split(fields, ' ', StringSplitOptions.RemoveEmptyEntries);
        if (count is < 2 or > 5) return null;
        for (var i = 0; i < count - 1; ++i)
        {
            var start = close + 1 + fields[i].Start.Value;
            if (!ChatWebUrls.TryReadBare(text, start, out var end, out _) ||
                end != close + 1 + fields[i].End.Value) return null;
        }
        var last = fields[count - 1];
        var file = tail[last].ToString();
        if (!RelativeSourceFile().IsMatch(file) || InvalidWindowsPath(file)) return null;
        if (character >= first.Start && character < first.End) return first;
        var fileStart = close + 1 + last.Start.Value;
        return character >= fileStart && character < fileStart + file.Length
            ? new(file, null, null, fileStart, fileStart + file.Length) : null;
    }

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
        // A bare IPv4:port in terminal prose is not a source location. Keep
        // explicit paths (./127.0.0.1), line:column and MSBuild positions.
        if (column is null && line <= ushort.MaxValue && region.Length > path.Length &&
            region.ValueSpan[path.Length] == ':' && IsBareIPv4(path)) return null;
        return new(path, line, column, region.Index, region.Index + region.Length);
    }

    private static bool IsBareIPv4(ReadOnlySpan<char> path)
    {
        if (path.Length is < 7 or > 15 || !char.IsAsciiDigit(path[0])) return false;
        Span<Range> octets = stackalloc Range[5];
        if (path.Split(octets, '.') != 4) return false;
        foreach (var range in octets[..4])
            if (path[range].Length > 3 || !byte.TryParse(path[range], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return false;
        return true;
    }

    public TerminalLinkCell? WrappedStart { get; private init; }
    public TerminalLinkCell? WrappedEnd { get; private init; }
    public bool IsWrappedLocalDiagnostic => WrappedStart.HasValue;

    private static TerminalCompilerLink? AtWrappedLocalDiagnostic(TerminalRenderSnapshot screen, (int Row, int Col) cell)
    {
        if (TerminalLogicalLink.Collect(screen, cell.Row) is not { } logical) return null;
        var row = logical.Segments.First(part => part.Row == cell.Row);
        if ((uint)cell.Col >= (uint)row.Text.Length) return null;
        var at = row.StartOffset + cell.Col;
        if (At(logical.Text, at, windows: false) is not { Line: > 0, Column: > 0 } location ||
            !location.Path.StartsWith("./", StringComparison.Ordinal) || location.Path.Length > 1024 ||
            location.IsGrepToken || location.IsNodeEsmFrame || location.IsPythonTraceback ||
            location.IsUnixQuotedEnoent || location.End >= logical.RawLength - 1)
            return null;

        // Do not reinterpret terminal text as an absolute, home, shell or
        // foreign path. Existing workspace ownership and file verification
        // are still required to open this single diagnostic form.
        foreach (var component in location.Path[2..].Split('/'))
            if (component is "" or "." or ".." ||
                component.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-' or '.' or '@')))
                return null;
        if (!logical.Text.AsSpan(location.Start, location.End - location.Start).SequenceEqual(
                (location.Path + ":" + location.Line.Value.ToString(CultureInfo.InvariantCulture) +
                 ":" + location.Column.Value.ToString(CultureInfo.InvariantCulture)).AsSpan()))
            return null;

        var start = Map(location.Start);
        var end = Map(location.End - 1);
        if (start.Row == end.Row) return null;
        return location with
        {
            Start = Math.Max(row.StartOffset, location.Start) - row.StartOffset,
            End = Math.Min(row.EndOffset, location.End) - row.StartOffset,
            WrappedStart = start,
            WrappedEnd = end
        };

        TerminalLinkCell Map(int offset)
        {
            var part = logical.Segments.First(segment => offset < segment.EndOffset);
            return new(part.Row, offset - part.StartOffset);
        }
    }

    public static TerminalCompilerLink? AtCell(TerminalRenderSnapshot screen, (int Row, int Col) cell) =>
        AtCell(screen, cell, OperatingSystem.IsWindows());

    internal static TerminalCompilerLink? AtCell(TerminalRenderSnapshot screen, (int Row, int Col) cell, bool windows)
    {
        if ((uint)cell.Row >= (uint)screen.Lines.Length) return null;
        var row = screen.Lines[cell.Row];
        if (row.Length > MaximumRowLength || (uint)cell.Col >= (uint)row.Length) return null;
        if (TerminalLogicalLink.HasUnprojectableInkInVisibleLogicalRows(screen, cell.Row)) return null;
        if (!windows && TerminalLogicalLink.IsSoftWrapped(screen, cell.Row) &&
            AtWrappedLocalDiagnostic(screen, cell) is { } wrapped) return wrapped;
        // A wide character at the right edge wraps BEFORE the last cell.
        // A mixed list depends on its whole row, so reject both targets when
        // the next glyph might be a suffix, including a clipped next row.
        var list = row[0].Char == '"';
        if (list)
        {
            if (row.Length < 2 || row[^1].Char != ' ') return null;
            if (row[^2].Char != ' ' && (cell.Row + 1 >= screen.Lines.Length ||
                screen.Lines[cell.Row + 1] is not { Length: >= 2 } next ||
                (next[1].Flags & TerminalCellFlags.WideContinuation) != 0)) return null;
        }
        // Preserve physical columns, including continuations of wide glyphs.
        var content = string.Create(row.Length, row, (span, cells) =>
        {
            for (var i = 0; i < cells.Length; i++)
                span[i] = char.IsControl(cells[i].AddressChar) ? ' ' : cells[i].AddressChar;
        });
        var link = At(content, cell.Col, windows);
        if (link is null && !windows && OperatingSystem.IsLinux())
            link = StandaloneRelativeFileAtCell(screen, cell, row, content);
        if (link is { IsStandaloneRelativeFile: true }) return link;
        if (link is null || link.IsGrepToken &&
            (link.End >= row.Length || TerminalLogicalLink.IsSoftWrapped(screen, cell.Row))) return null;
        if (link.IsUnixQuotedEnoent)
        {
            if (screen.KnownHardDiagnosticRows.Count != screen.Lines.Length ||
                !screen.KnownHardDiagnosticRows[cell.Row] || TerminalLogicalLink.IsSoftWrapped(screen, cell.Row) ||
                link.End + EnoentQuotedTail.Length >= row.Length) return null;
            for (var index = link.Start - EnoentQuotedLead.Length; index < link.End + EnoentQuotedTail.Length; index++)
                if (row[index].HasWideScalar || (row[index].Flags & TerminalCellFlags.WideContinuation) != 0 ||
                    char.IsControl(row[index].Char))
                    return null;
            return link;
        }
        // A closing parenthesis on the right edge could hide a wrapped suffix.
        if (link is { IsNodeEsmFrame: true } && (link.End + 1 == row.Length ||
            windows && TerminalLogicalLink.IsSoftWrapped(screen, cell.Row))) return null;
        // A stack frame, quoted location or Windows diagnostic may start after a
        // lead-in that is itself a continuation of an unrelated path.
        if (!list && link.Start != 0 && content[link.Start - 1] != '"' &&
            !link.IsPythonTraceback && !link.IsNodeEsmFrame && !link.IsUnixQuotedEnoent && !windows)
            return link;

        // The rendered VT snapshot does not distinguish a soft-wrapped row
        // from a hard break. Never mistake the suffix of a foreign/absolute
        // token for a new relative filename at an ambiguous row boundary.
        if (cell.Row == 0) return screen.ScrollbackCount == 0 ? link : null;
        var previous = screen.Lines[cell.Row - 1];
        if (previous.Length == 0) return link;
        var boundary = row.Length > 1 && (row[1].Flags & TerminalCellFlags.WideContinuation) != 0
            ? Math.Max(0, previous.Length - 2) : previous.Length - 1;
        return previous.Skip(boundary).Any(last =>
            (last.Flags & TerminalCellFlags.WideContinuation) != 0 ||
            !char.IsWhiteSpace(last.Char) && !char.IsControl(last.Char)) ? null : link;
    }

    private static TerminalCompilerLink? StandaloneRelativeFileAtCell(TerminalRenderSnapshot screen,
        (int Row, int Col) cell, TerminalCell[] row, string content)
    {
        // No guessing at resized/cropped or soft-wrapped suffixes. A complete
        // row also needs padding beyond the hit, rather than a right-edge cut.
        if (screen.KnownHardDiagnosticRows.Count != screen.Lines.Length ||
            !screen.KnownHardDiagnosticRows[cell.Row] || TerminalLogicalLink.IsSoftWrapped(screen, cell.Row)) return null;
        // The rendered grid exposes a visible token and blank padding, not
        // a filesystem identity for names containing trailing ASCII spaces.
        var literal = content.AsSpan().TrimEnd(' ');
        if (literal.Length is < 4 or > 1024 || literal.Length >= row.Length - 1 ||
            cell.Col >= literal.Length) return null;
        for (var i = 0; i < literal.Length; i++)
            if (row[i].Char != literal[i] || row[i].HasWideScalar || row[i].CombiningSuffix is not null ||
                (row[i].Flags & (TerminalCellFlags.WideContinuation | TerminalCellFlags.ScalarContinuation)) != 0 ||
                !char.IsAsciiLetterOrDigit(literal[i]) && literal[i] is not ('/' or '_' or '-' or '.' or '@'))
                return null;
        for (var i = literal.Length; i < row.Length; i++)
            if (row[i].Char != ' ' || row[i].HasWideScalar || row[i].CombiningSuffix is not null ||
                (row[i].Flags & (TerminalCellFlags.WideContinuation | TerminalCellFlags.ScalarContinuation)) != 0)
                return null;
        var path = literal.ToString();
        // An ordinary directory-qualified file (optionally with ./), with
        // a literal extension. Refuse traversal, aliases, absolute and home
        // paths, hidden components, URLs, quotes, spaces and generic basenames.
        var parts = path.Split('/');
        var first = path.StartsWith("./", StringComparison.Ordinal) ? 1 : 0;
        if (parts.Length - first < 2) return null;
        foreach (var part in parts.Skip(first))
            if (part.Length == 0 || part[0] == '.' || part[^1] == '.') return null;
        var file = parts[^1];
        var dot = file.LastIndexOf('.');
        if (dot <= 0 || dot == file.Length - 1 || !file[(dot + 1)..].All(char.IsAsciiLetterOrDigit)) return null;
        return new(path, null, null, 0, literal.Length) { IsStandaloneRelativeFile = true };
    }

    public static TerminalCompilerLink? At(string text, int character) =>
        At(text, character, OperatingSystem.IsWindows());

    internal static TerminalCompilerLink? At(string text, int character, bool windows)
    {
        if (text.Length is 0 or > MaximumRowLength || (uint)character >= (uint)text.Length) return null;
        try
        {
            // Never retry an inner word of a malformed quotation or URL.
            if (text[0] == '"') return MixedSourceList(text, character, windows);
            var rowText = text.AsSpan().TrimStart();
            if (rowText.StartsWith(EnoentQuotedLead.AsSpan(0, EnoentQuotedLead.Length - 1), StringComparison.Ordinal))
                return windows || !rowText.StartsWith(EnoentQuotedLead, StringComparison.Ordinal) ? null
                    : QuotedEnoent(text, text.Length - rowText.Length, character);
            // Do not restart at a relative-looking word inside a malformed file URI.
            var fileFrame = text.IndexOf("(file:", StringComparison.OrdinalIgnoreCase);
            if (fileFrame >= 0 && character > fileFrame ||
                (rowText.StartsWith("at ", StringComparison.Ordinal) || rowText.StartsWith("at\t", StringComparison.Ordinal)) &&
                rowText.Contains("file:/", StringComparison.OrdinalIgnoreCase))
            {
                if (windows) return ReadWindowsNodeEsmFrame(text, character);
                var frame = NodeEsmFrame().Match(text);
                if (!frame.Success || frame.Groups["path"].ValueSpan.Contains("//", StringComparison.Ordinal) ||
                    ReadMatch(frame, frame.Groups["link"], character, windows: false) is not { } node) return null;
                return node with { Path = node.Path.Replace("%20", " ", StringComparison.Ordinal), IsNodeEsmFrame = true };
            }
            if (rowText.StartsWith(QuotedLead, StringComparison.Ordinal))
                return QuotedDiagnostic(text, text.Length - rowText.Length + QuotedLead.Length, character, windows);
            if (rowText.StartsWith("File \"", StringComparison.Ordinal))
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
                var relativeSee = WindowsRelativeSeeDiagnostic().Match(text);
                if (relativeSee.Success)
                    return ReadMatch(relativeSee, relativeSee.Groups["link"], character, windows: true);
                var row = WindowsDiagnosticRow().Match(text);
                // A complete MSBuild location wins even when its explanation
                // contains another filename. Only colon diagnostics use a lead-in.
                var msBuild = row.Success && text[row.Groups["line"].Index - 1] == '(';
                if (!msBuild && EmbeddedWindowsStart(text) is { } start)
                {
                    // Keep cell indices in the original row. Never retry a
                    // shorter suffix of an invalid drive, share or device.
                    row = WindowsDiagnosticRow().Match(text, start, text.Length - start);
                    if (!row.Success || row.Groups["path"].Index != start ||
                        text[row.Groups["line"].Index - 1] != ':') return null;
                }
                if (row.Success) return ReadMatch(row, row.Groups["link"], character, windows: true);
                if (text.Contains('\\') || text.Contains("//", StringComparison.Ordinal) || WindowsAbsolutePrefix().IsMatch(text))
                    return null;
            }
            else if (text.Contains('(') && UnixParenthesizedLocation().Match(text) is { Success: true } locationMatch)
                return ReadMatch(locationMatch, locationMatch, character, windows: false);

            if (!windows)
            {
                foreach (Match match in GrepTokens().Matches(text))
                {
                    var literal = match.Groups["literal"];
                    if (character < literal.Index || character >= literal.Index + literal.Length) continue;
                    var location = match.Groups["location"];
                    if (ReadMatch(match, location, location.Index, windows: false) is not { } fallback) return null;
                    return new(literal.Value, null, null, literal.Index, literal.Index + literal.Length)
                    {
                        IsGrepToken = true,
                        Fallback = character < fallback.End ? fallback : null
                    };
                }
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
