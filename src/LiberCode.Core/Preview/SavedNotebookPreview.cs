using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Preview;

public enum SavedNotebookCellKind { Raw, Markdown, Code }
public enum SavedNotebookOutputKind { Text, HtmlSource }
public sealed record SavedNotebookOutput(SavedNotebookOutputKind Kind, string Text);
public sealed record SavedNotebookCell(SavedNotebookCellKind Kind, string Source, IReadOnlyList<SavedNotebookOutput> Outputs);
public sealed record SavedNotebookDocument(string Language, IReadOnlyList<SavedNotebookCell> Cells)
{
    public IReadOnlyList<SavedNotebookPlot> Plots { get; init; } = [];
    public bool HasOmittedPlots { get; init; }
}

/// <summary>A bounded parser for already-saved Jupyter 4 data. No kernel, links, active markup, or external resources.</summary>
public static class SavedNotebookPreview
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public const int MaximumCells = 500;
    public const int MaximumOutputGroups = 100;
    public const int MaximumSegmentChars = 256_000;
    private const int MaximumDocumentChars = 1_048_576;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool IsCandidate(string path) => Path.GetExtension(path).Equals(".ipynb", StringComparison.OrdinalIgnoreCase);

    public static SavedNotebookDocument Parse(ReadOnlyMemory<byte> bytes, CancellationToken token = default)
    {
        if (bytes.Length is 0 or > MaximumBytes) throw new InvalidDataException("notebook-size");
        if (bytes.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        _ = StrictUtf8.GetCharCount(bytes.Span);
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = json.RootElement;
        var cells = Property(root, "cells");
        if (!Property(root, "nbformat").ValueEqualsNumber(4) || cells.ValueKind != JsonValueKind.Array ||
            cells.GetArrayLength() > MaximumCells) throw new InvalidDataException("notebook-unsupported");

        var metadata = Property(root, "metadata");
        var kernel = Property(metadata, "kernelspec");
        var kernelName = String(Property(kernel, "name"))?.ToLowerInvariant();
        var language = FirstNonempty(String(Property(Property(metadata, "language_info"), "name")),
            String(Property(kernel, "language"))) ??
            (kernelName == "python3" ? "python" : kernelName is not null &&
             (kernelName == "julia" || kernelName.StartsWith("julia-", StringComparison.Ordinal)) ? "julia" : "");
        language = new string(language.Where(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '#' or '-').Take(40).ToArray());

        var parsed = new List<SavedNotebookCell>(cells.GetArrayLength());
        var pngs = new SavedNotebookPngs();
        var chars = 0;
        foreach (var cell in cells.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var kind = String(Property(cell, "cell_type")) switch
            {
                "markdown" => SavedNotebookCellKind.Markdown,
                "code" => SavedNotebookCellKind.Code,
                _ => SavedNotebookCellKind.Raw
            };
            var source = Text(Property(cell, "source"));
            var outputs = new List<SavedNotebookOutput>();
            ReadOutputs(Property(cell, "outputs"), outputs, kind == SavedNotebookCellKind.Code ? pngs : null, parsed.Count + 1, token);
            chars += source.Length + outputs.Sum(output => output.Text.Length);
            if (chars > MaximumDocumentChars) throw new InvalidDataException("notebook-too-much-text");
            parsed.Add(new(kind, source, outputs.AsReadOnly()));
        }
        return new(language.Length == 0 ? "text" : language, parsed.AsReadOnly()) { Plots = pngs.Plots, HasOmittedPlots = pngs.Omitted };
    }

    private static void ReadOutputs(JsonElement items, List<SavedNotebookOutput> outputs, SavedNotebookPngs? pngs,
        int cell, CancellationToken token)
    {
        if (items.ValueKind != JsonValueKind.Array) return;
        string? stream = null;
        var count = 0;
        var pending = new StringBuilder();
        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            pngs?.Observe(item, cell, ++index, token);
            var type = String(Property(item, "output_type"));
            var name = String(Property(item, "name"));
            var chunk = Property(item, "text");
            var isStream = type == "stream" && name is "stdout" or "stderr" &&
                chunk.ValueKind is JsonValueKind.String or JsonValueKind.Array &&
                Property(item, "data").ValueKind == JsonValueKind.Undefined;
            if (stream is not null && (!isStream || stream != name)) FinishStream();
            if (isStream)
            {
                stream = name;
                pending.Append(Text(chunk));
                if (pending.Length > MaximumSegmentChars) throw new InvalidDataException("notebook-cell-too-large");
                continue;
            }

            Count();
            var data = Property(item, "data");
            var html = Text(Property(data, "text/html"));
            if (!string.IsNullOrWhiteSpace(html))
            {
                outputs.Add(new(SavedNotebookOutputKind.HtmlSource, html));
                continue;
            }
            var plain = Text(Property(data, "text/plain"));
            var markdown = Property(data, "text/markdown");
            var raw = chunk.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? Text(chunk) :
                !string.IsNullOrWhiteSpace(Plain(plain)) ? plain :
                markdown.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? Text(markdown) :
                Traceback(Property(item, "traceback"));
            var text = type == "stream" ? StreamText(raw) : Plain(raw);
            if (type == "error" && string.IsNullOrWhiteSpace(text))
                text = string.Join(": ", new[] { "ename", "evalue" }.Select(field => Plain(Text(Property(item, field))))
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            if (!string.IsNullOrWhiteSpace(text)) outputs.Add(new(SavedNotebookOutputKind.Text, text));
        }
        if (stream is not null) FinishStream();

        void Count()
        {
            if (++count > MaximumOutputGroups) throw new InvalidDataException("notebook-too-many-outputs");
        }

        void FinishStream()
        {
            Count();
            var text = StreamText(pending.ToString());
            if (!string.IsNullOrWhiteSpace(text)) outputs.Add(new(SavedNotebookOutputKind.Text, text));
            pending.Clear();
            stream = null;
        }
    }

    private static string Traceback(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) return Text(value);
        var result = new StringBuilder();
        var previous = false;
        foreach (var frame in value.EnumerateArray())
        {
            if (frame.ValueKind != JsonValueKind.String) continue;
            if (previous && (result.Length == 0 || result[^1] != '\n')) result.Append('\n');
            result.Append(Plain(Text(frame)));
            previous = true;
            if (result.Length > MaximumSegmentChars) throw new InvalidDataException("notebook-cell-too-large");
        }
        return result.ToString();
    }

    private static string Text(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()!;
            if (text.Length <= MaximumSegmentChars) return text;
            throw new InvalidDataException("notebook-cell-too-large");
        }
        if (value.ValueKind != JsonValueKind.Array) return "";
        var result = new StringBuilder();
        foreach (var part in value.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.String) continue;
            result.Append(part.GetString());
            if (result.Length > MaximumSegmentChars) throw new InvalidDataException("notebook-cell-too-large");
        }
        return result.ToString();
    }

    private static readonly Regex Osc = new(@"(?:\x1b\]|\x9d)[^\x07\x1b\x9c\x9d]*(?:\x07|\x1b\\|\x9c)",
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500));
    private static readonly Regex Csi = new(@"(?:\x1b\[|\x9b)[0-?]*[ -/]*[@-~]",
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500));

    private static string Plain(string value) => Csi.Replace(Osc.Replace(value, ""), "");

    private static readonly Regex SavedStreamCsi = new(@"(?:\x1b\x00*\[|\x9b)[0-?\x00]*[ -/]*[@-~]",
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500));
    private static readonly Regex SavedLineErase = new(@"(?:\x1b\x00*\[|\x9b)[0-9;\x00]*K",
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500));

    private static string StreamText(string raw)
    {
        var text = Osc.Replace(raw, "").Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.Contains('\r') && !SavedLineErase.IsMatch(text))
            return SavedStreamCsi.Replace(text, "");
        var output = new StringBuilder();
        var start = 0;
        for (var end = 0; end <= text.Length; end++)
        {
            if (end < text.Length && text[end] != '\n') continue;
            var row = text[start..end];
            if (!SavedLineErase.IsMatch(row) || !ReplayRow(row, edits: true, output))
                ReplayRow(SavedStreamCsi.Replace(row, ""), edits: false, output);
            if (end < text.Length) output.Append('\n');
            if (output.Length > MaximumSegmentChars) throw new InvalidDataException("notebook-cell-too-large");
            start = end + 1;
        }
        return output.ToString();
    }

    private static bool ReplayRow(string row, bool edits, StringBuilder output)
    {
        if (!edits && !row.Contains('\r')) { output.Append(row); return true; }
        var line = new List<string?>();
        var cursor = 0;
        var eraseBudget = row.Length * 4;
        var at = 0;
        if (edits)
        {
            foreach (Match match in SavedStreamCsi.Matches(row))
            {
                Write(row.AsSpan(at, match.Index - at));
                at = match.Index + match.Length;
                var control = match.Value;
                var prefix = control[0] == '\x9b' ? 1 : control.IndexOf('[') + 1;
                var parameters = control[prefix..^1].Replace("\0", "", StringComparison.Ordinal);
                if (parameters.Any(ch => !char.IsAsciiDigit(ch) && ch != ';')) continue;
                var split = parameters.IndexOf(';');
                var first = split < 0 ? parameters.AsSpan() : parameters.AsSpan(0, split);
                var count = 0;
                foreach (var digit in first)
                {
                    // Clamp before arithmetic: an arbitrarily large numeric
                    // cursor address cannot allocate arbitrarily many columns.
                    count = Math.Min(Math.Max(3, row.Length + 1), count * 10 + digit - '0');
                }
                var distance = Math.Max(1, count);
                switch (control[^1])
                {
                    case 'C': cursor = Math.Min(Math.Max(row.Length, line.Count), cursor + distance); break;
                    case 'D': cursor = Math.Max(0, cursor - distance); break;
                    case 'G': cursor = Math.Min(Math.Max(row.Length, line.Count), distance - 1); break;
                    case 'K' when count <= 2:
                        var boundary = Math.Min(line.Count, cursor + (count == 1 ? 1 : 0));
                        eraseBudget -= count == 0 ? line.Count - boundary : count == 1 ? boundary : line.Count;
                        if (eraseBudget < 0) return false;
                        if (count == 2) { line.Clear(); break; }
                        if (boundary > 0 && boundary < line.Count && line[boundary] is null)
                        {
                            line[boundary - 1] = " ";
                            line[boundary] = " ";
                        }
                        if (count == 0) line.RemoveRange(boundary, line.Count - boundary);
                        else for (var column = 0; column < boundary; column++) line[column] = " ";
                        break;
                }
            }
        }
        Write(row.AsSpan(at));
        foreach (var column in line) if (column is not null) output.Append(column);
        return true;

        void Write(ReadOnlySpan<char> text)
        {
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value == '\r') { cursor = 0; continue; }
                var width = Width(rune);
                if (width == 0)
                {
                    var prior = cursor - 1;
                    if (prior >= line.Count) continue;
                    if (prior >= 0 && line[prior] is null) prior--;
                    if (prior >= 0) line[prior] += rune.ToString();
                    else { if (line.Count == 0) line.Add(""); line[0] = rune.ToString() + line[0]; }
                    continue;
                }
                while (line.Count < cursor + width) line.Add(" ");
                for (var column = cursor; column < cursor + width; column++)
                {
                    if (line[column] is null && column > 0) line[column - 1] = " ";
                    if (column + 1 < line.Count && line[column + 1] is null) line[column + 1] = " ";
                    line[column] = " ";
                }
                line[cursor] = rune.ToString();
                if (width == 2) line[cursor + 1] = null;
                cursor += width;
            }
        }

        static int Width(Rune rune)
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return 0;
            var v = rune.Value;
            return v is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or
                >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE6F or >= 0xFF01 and <= 0xFF60 or
                >= 0xFFE0 and <= 0xFFE6 or >= 0x1F000 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
        }
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? String(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? FirstNonempty(string? first, string? second) =>
        first is { Length: > 0 } ? first : second is { Length: > 0 } ? second : null;

    private static bool ValueEqualsNumber(this JsonElement value, int number) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var actual) && actual == number;
}
