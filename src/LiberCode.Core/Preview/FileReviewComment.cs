using LiberCode.Core.Composer;

namespace LiberCode.Core.Preview;

/// <summary>Plain fields from an already-authorized source; not a file opener or a prompt.</summary>
public sealed class FileReviewComment
{
    public const int MaximumSelectedLines = 200;

    private FileReviewComment(string path, string range, string text, string source, bool preserveSourceEnd = false, string? sourceLanguage = null)
    {
        FilePath = path;
        Range = range;
        Text = text;
        Source = source;
        _preserveSourceEnd = preserveSourceEnd;
        _sourceLanguage = sourceLanguage;
    }

    public string FilePath { get; }
    public string Range { get; }
    public string Text { get; }
    public string Source { get; }
    private readonly bool _preserveSourceEnd;
    private readonly string? _sourceLanguage;

    public static FileReviewComment? Create(string relativePath, string source, int first, int last, string note)
    {
        if (!HasLiteralPath(relativePath) || !HasNote(note) ||
            source.Length is 0 or > 65536 || first < 1 || last < first || last - first >= MaximumSelectedLines) return null;
        var lines = PreviewTextDecoder.SplitSourceLines(source);
        if (last > lines.Length) return null;
        var range = first == last ? FormattableString.Invariant($"L{first}") :
            FormattableString.Invariant($"L{first} to L{last}");
        return new(relativePath, range, note.Trim(), string.Join("\n", lines, first - 1, last - first + 1));
    }

    public static FileReviewComment? CreateSingleReviewedLine(string relativePath, int line, string source, string note)
    {
        if (!HasLiteralPath(relativePath) || !HasNote(note) || line <= 0 ||
            source.Length > 65536 || source.IndexOfAny(['\r', '\n', '\0']) >= 0) return null;
        return new(relativePath, FormattableString.Invariant($"L{line}"), note.Trim(), source, preserveSourceEnd: true);
    }

    /// <summary>Exact right-side lines already admitted by one displayed patch hunk; no path is opened.</summary>
    public static FileReviewComment? CreateReviewedRange(string relativePath, int first,
        IReadOnlyList<string> sourceLines, string note)
    {
        if (!HasLiteralPath(relativePath) || !HasNote(note) || first <= 0 ||
            sourceLines.Count is < 2 or > MaximumSelectedLines ||
            (long)first + sourceLines.Count - 1 > int.MaxValue) return null;
        var length = sourceLines.Count - 1;
        foreach (var line in sourceLines)
        {
            if (line.Length > 65536 - length || line.IndexOfAny(['\r', '\n', '\0']) >= 0) return null;
            length += line.Length;
        }
        var last = first + (sourceLines.Count - 1);
        return new(relativePath, FormattableString.Invariant($"L{first} to L{last}"),
            note.Trim(), string.Join("\n", sourceLines), preserveSourceEnd: true);
    }

    /// <summary>One exact original replacement pair already admitted by a complete local hunk.
    /// A passive clipboard comment only; neither side confers file or editing authority.</summary>
    public static FileReviewComment? CreateReviewedReplacementPair(string relativePath, int oldNumber, int newNumber,
        string before, string after, string note)
    {
        if (!HasLiteralPath(relativePath) || !HasNote(note) || oldNumber <= 0 || newNumber <= 0 ||
            before.IndexOfAny(['\r', '\n', '\0']) >= 0 || after.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return null;
        var header = FormattableString.Invariant($"@@ -{oldNumber},1 +{newNumber},1 @@");
        if ((long)header.Length + 4 + before.Length + after.Length > 65536) return null;
        var range = FormattableString.Invariant($"old L{oldNumber} to new L{newNumber}");
        return new(relativePath, range, note.Trim(), header + "\n-" + before + "\n+" + after,
            preserveSourceEnd: true, sourceLanguage: "diff");
    }

    /// <summary>One exact admitted old-side row, without opening or reconstructing the old file.</summary>
    public static FileReviewComment? CreateDeletedReviewedLine(string relativePath, int oldNumber, string source, string note)
    {
        if (!HasLiteralPath(relativePath) || !HasNote(note) || oldNumber <= 0 ||
            source.Length >= 65536 || source.IndexOfAny(['\r', '\n', '\0']) >= 0) return null;
        return new(relativePath, FormattableString.Invariant($"old L{oldNumber}"), note.Trim(), "-" + source,
            preserveSourceEnd: true, sourceLanguage: "diff");
    }

    private static bool HasLiteralPath(string path) =>
        path.Length is > 0 and <= 1024 && !path.Any(char.IsControl) &&
        !path.Contains('\\') && !path.Contains(':') &&
        !path.Split('/').Any(segment => segment is "" or "." or "..");

    private static bool HasNote(string note) => note.Length <= 4000 && !string.IsNullOrWhiteSpace(note) && !note.Contains('\0');

    public string FormatSource()
    {
        var language = _sourceLanguage ?? Path.GetExtension(FilePath).TrimStart('.').ToLowerInvariant();
        if (language.Length is 0 or > 24 || !language.All(char.IsAsciiLetterOrDigit)) language = "text";
        return Fence(language, Source, _preserveSourceEnd);
    }

    // No path, note or source fragment is interpreted as Markdown metadata.
    public string ToMarkdown() => Fence("text", $"{FilePath} {Range}\n{Text}") + "\n\n" + FormatSource();

    private static string Fence(string language, string body, bool preserveEnd = false)
    {
        var fence = MarkdownCodeFenceEdit.FenceFor(body);
        return $"{fence}{language}\n{(preserveEnd ? body : body.TrimEnd())}\n{fence}";
    }
}
