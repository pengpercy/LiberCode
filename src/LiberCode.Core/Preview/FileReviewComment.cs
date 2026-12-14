using LiberCode.Core.Composer;

namespace LiberCode.Core.Preview;

/// <summary>Plain fields from an already-authorized source; not a file opener or a prompt.</summary>
public sealed class FileReviewComment
{
    public const int MaximumSelectedLines = 200;

    private FileReviewComment(string path, string range, string text, string source)
    {
        FilePath = path;
        Range = range;
        Text = text;
        Source = source;
    }

    public string FilePath { get; }
    public string Range { get; }
    public string Text { get; }
    public string Source { get; }

    public static FileReviewComment? Create(string relativePath, string source, int first, int last, string note)
    {
        if (relativePath.Length is 0 or > 1024 || relativePath.Any(char.IsControl) ||
            relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Split('/').Any(segment => segment is "" or "." or "..") ||
            source.Length is 0 or > 65536 || first < 1 || last < first || last - first >= MaximumSelectedLines ||
            note.Length > 4000 || string.IsNullOrWhiteSpace(note) || note.Contains('\0')) return null;
        var lines = PreviewTextDecoder.SplitSourceLines(source);
        if (last > lines.Length) return null;
        var range = first == last ? FormattableString.Invariant($"L{first}") :
            FormattableString.Invariant($"L{first} to L{last}");
        return new(relativePath, range, note.Trim(), string.Join("\n", lines, first - 1, last - first + 1));
    }

    public string FormatSource()
    {
        var language = Path.GetExtension(FilePath).TrimStart('.').ToLowerInvariant();
        if (language.Length is 0 or > 24 || !language.All(char.IsAsciiLetterOrDigit)) language = "text";
        return Fence(language, Source);
    }

    // No path, note or source fragment is interpreted as Markdown metadata.
    public string ToMarkdown() => Fence("text", $"{FilePath} {Range}\n{Text}") + "\n\n" + FormatSource();

    private static string Fence(string language, string body)
    {
        var fence = MarkdownCodeFenceEdit.FenceFor(body);
        return $"{fence}{language}\n{body.TrimEnd()}\n{fence}";
    }
}
