// Adapted from T3 Code packages/shared/src/grepOutput.ts at 15a3ce8.
/*
MIT License

Copyright (c) 2026 T3 Tools Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

/// <summary>Provider-reported display labels. Neither a resolved path nor permission to read it.</summary>
public sealed record GrepMatch(string FileName, int? Line = null, string? Preview = null);

public static partial class GrepOutput
{
    private const int PreviewBudget = 8000;
    private const int NoteMax = 500;
    private enum RipgrepForm { Unknown, Inline, Heading }

    [GeneratedRegex(@"^(?:Found [0-9]+ (?:match|file)|No (?:files|matches) found)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Summary();
    [GeneratedRegex(@"^Found [0-9]+ match(?:es)?(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MatchSummary();

    public static bool HasMatchSummary(string? output) =>
        output is { Length: <= TimelineToolOutput.MaximumCharacters } && MatchSummary().IsMatch(output.TrimStart());

    [GeneratedRegex(@"^File: (.+)$")]
    private static partial Regex FileHeading();
    [GeneratedRegex(@"^\s*(?:(?:Line |L)([0-9]+): ?|([0-9]+):)(.*)$")]
    private static partial Regex Numbered();
    [GeneratedRegex(@"^\s*[0-9]+-")]
    private static partial Regex ContextLine();
    [GeneratedRegex(@"^(\S.*?):([0-9]+):(.*)$")]
    private static partial Regex Inline();
    [GeneratedRegex(@"^(\S.*):$")]
    private static partial Regex ColonHeading();
    [GeneratedRegex(@"^\s+Line [0-9]+:")]
    private static partial Regex OpenCodeNumbered();
    [GeneratedRegex(@"^[0-9]+:")]
    private static partial Regex RipgrepNumbered();

    public static IReadOnlyList<GrepMatch>? Parse(string? output, string root)
    {
        if (string.IsNullOrEmpty(output) || output.Length > TimelineToolOutput.MaximumCharacters) return null;
        var matches = new List<GrepMatch>();
        var notes = new List<string>();
        string? file = null;
        var form = RipgrepForm.Unknown;
        var lines = output.Split('\n');
        if (lines.Length > TimelineToolOutput.MaximumLines) return null;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = TrimCr(lines[index]);
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                if (form == RipgrepForm.Heading) file = null;
                continue;
            }
            if (trimmed is "--" or "---" || Summary().IsMatch(trimmed)) continue;
            var heading = FileHeading().Match(trimmed);
            if (heading.Success)
            {
                file = heading.Groups[1].Value;
                form = RipgrepForm.Unknown;
                continue;
            }

            if (file is not null)
            {
                var numbered = Numbered().Match(line);
                if (numbered.Success)
                {
                    var group = numbered.Groups[1].Success ? numbered.Groups[1] : numbered.Groups[2];
                    if (!Add(file, group.ValueSpan, numbered.Groups[3].Value)) return null;
                    continue;
                }
                if (ContextLine().IsMatch(line)) return null;
            }

            var next = index + 1 < lines.Length ? TrimCr(lines[index + 1]) : "";
            var colon = ColonHeading().Match(line.TrimEnd());
            var inline = colon.Success && OpenCodeNumbered().IsMatch(next) ? Match.Empty : Inline().Match(line);
            if (form != RipgrepForm.Inline && RipgrepNumbered().IsMatch(next))
            {
                if (form == RipgrepForm.Unknown && Inline().IsMatch(next) && Inline().IsMatch(trimmed)) return null;
                file = line;
                form = RipgrepForm.Heading;
                continue;
            }
            if (inline.Success)
            {
                form = RipgrepForm.Inline;
                if (!Add(inline.Groups[1].Value, inline.Groups[2].ValueSpan, inline.Groups[3].Value)) return null;
                continue;
            }
            if (colon.Success)
            {
                file = colon.Groups[1].Value;
                form = RipgrepForm.Unknown;
                continue;
            }
            if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
            {
                notes.Add(trimmed);
                continue;
            }
            if (!line.TrimEnd().Any(char.IsWhiteSpace))
            {
                file = line;
                form = RipgrepForm.Unknown;
                continue;
            }
            return null;
        }

        if (matches.Count == 0) return null;
        var note = string.Join('\n', notes);
        if (note.Length > NoteMax)
        {
            var end = char.IsSurrogatePair(note[NoteMax - 1], note[NoteMax]) ? NoteMax - 1 : NoteMax;
            note = note[..end];
        }
        var available = PreviewBudget - note.Length;
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            if (match.Preview is { } text && text.Length <= available) available -= text.Length;
            else matches[i] = match with { Preview = null };
        }
        if (note.Length > 0) matches.Add(new(IsDisplayLabel(root) ? root : ".", Preview: note));
        return matches;

        bool Add(string path, ReadOnlySpan<char> number, string text)
        {
            if (!IsDisplayLabel(path) || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1)
                return false;
            matches.Add(new(path, row, text));
            return true;
        }
    }

    /// <summary>Projects known local grep payloads into the existing inert text disclosure.</summary>
    public static string? FormatForTimeline(string? output, string? root)
    {
        if (Parse(output, root ?? ".") is not { } matches) return TimelineToolOutput.RetainTail(output);
        var result = new StringBuilder();
        // A provider can interleave paths. Collect each actual display label
        // once, keeping first-seen group order and provider order within it.
        foreach (var group in matches.Where(match => match.Line.HasValue)
                     .GroupBy(match => match.FileName, StringComparer.Ordinal))
        {
            if (result.Length > 0) result.Append('\n');
            result.Append(group.Key).Append('\n');
            foreach (var match in group)
            {
                result.Append("  ").Append(match.Line.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)).Append(':');
                if (!string.IsNullOrEmpty(match.Preview)) result.Append(' ').Append(match.Preview);
                result.Append('\n');
            }
        }
        foreach (var note in matches.Where(match => !match.Line.HasValue))
        {
            if (result.Length > 0) result.Append('\n');
            result.Append(note.Preview);
        }
        if (result.Length > 0 && result[^1] == '\n') result.Length--;
        return TimelineToolOutput.RetainTail(result.ToString());
    }

    private static string TrimCr(string line) => line.EndsWith('\r') ? line[..^1] : line;
    private static bool IsDisplayLabel(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length <= TimelineToolOutput.MaximumPathCharacters &&
        !path.Any(c => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');
}
