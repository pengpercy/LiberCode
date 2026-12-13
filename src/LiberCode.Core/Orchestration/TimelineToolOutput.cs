using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Limits timeline payloads without changing what the provider executes or logging provider output.</summary>
public static partial class TimelineToolOutput
{
    // T3's command-output tail is also capped at 64 Ki UTF-16 units.
    public const int MaximumCharacters = 64 * 1024;
    public const int MaximumLines = 1000;
    public const int MaximumChangedFiles = 128;
    public const int MaximumPathCharacters = 4096;
    public const string TruncationMarker = "…\n";

    /// <summary>Retains the latest complete lines where possible. Limits include the visible truncation marker.</summary>
    public static string? RetainTail(string? output, int maxCharacters = MaximumCharacters, int maxLines = MaximumLines)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, TruncationMarker.Length + 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLines, 2);
        if (string.IsNullOrEmpty(output) || output.Length <= maxCharacters && LineStart(output, maxLines) == 0)
            return output;

        var minIndex = Math.Max(output.Length - (maxCharacters - TruncationMarker.Length), LineStart(output, maxLines - 1));
        if (minIndex <= 0) return output;
        if (minIndex < output.Length && !(output[minIndex - 1] == '\n' ||
            output[minIndex - 1] == '\r' && output[minIndex] != '\n'))
        {
            // Prefer a full retained line. When the final line alone is too
            // long, drop only whole text elements from its head instead.
            var nextLine = minIndex;
            while (nextLine < output.Length && output[nextLine] is not ('\r' or '\n')) nextLine++;
            if (nextLine < output.Length)
            {
                nextLine += output[nextLine] == '\r' && nextLine + 1 < output.Length && output[nextLine + 1] == '\n' ? 2 : 1;
            }
            if (nextLine < output.Length) minIndex = nextLine;
            else
            {
                var boundary = 0;
                while (boundary < minIndex)
                    boundary += StringInfo.GetNextTextElementLength(output.AsSpan(boundary));
                minIndex = boundary;
            }
        }

        return string.Concat(TruncationMarker, output.AsSpan(minIndex));
    }

    // Only recorded plain-text commands use the quarter-budget rule. An escape
    // sequence in another payload must never become a new cut point here.
    public static string? RetainCommandTail(string? output)
    {
        if (output is null || output.Length <= MaximumCharacters || output.Contains('\u001b') ||
            output.AsSpan().IndexOfAnyInRange('\u0080', '\u009f') >= 0)
            return RetainTail(output);

        var tail = CommandTail(output, MaximumCharacters - TruncationMarker.Length);
        return string.Concat(TruncationMarker, tail.Text);
    }

    // The caller budgets the native truncation marker separately from the payload.
    internal static (string Text, bool Truncated) CommandTail(string output, int budget)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(budget, 1);
        var start = Math.Max(output.Length - budget, LineStart(output, MaximumLines - 1));
        if (start == 0) return (output, false);
        if (start == output.Length || output[start - 1] == '\n' ||
            output[start - 1] == '\r' && output[start] != '\n') return (output[start..], true);

        var distance = output.AsSpan(start).IndexOfAny('\r', '\n');
        if (distance >= 0 && distance * 4L < budget)
        {
            var end = start + distance;
            var next = end + (output[end] == '\r' && end + 1 < output.Length && output[end + 1] == '\n' ? 2 : 1);
            return (output[next..], true);
        }

        // Keep the useful end of a long diagnostic instead of only the short
        // final status line. Never retain half a grapheme at the cut.
        var boundary = output.AsSpan(0, start).LastIndexOfAny('\r', '\n') + 1;
        while (boundary < start)
            boundary += StringInfo.GetNextTextElementLength(output.AsSpan(boundary));
        return (output[boundary..], true);
    }

    private static int LineStart(string text, int keep)
    {
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            var next = i + 1;
            if (text[i] == '\n' && i > 0 && text[i - 1] == '\r') i--;
            if (--keep == 0) return next;
        }
        return 0;
    }

    /// <summary>Display labels only; this never resolves a path or authorizes a file action.</summary>
    public static IReadOnlyList<string>? RetainChangedFiles(IReadOnlyList<string>? paths)
    {
        if (paths is not { Count: > 0 }) return paths;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(Math.Min(paths.Count, MaximumChangedFiles));
        foreach (var path in paths)
        {
            if (IsDisplayablePath(path) && unique.Add(path)) result.Add(path);
            if (result.Count == MaximumChangedFiles) break;
        }
        return result;
    }

    /// <summary>Preserves a file/diff affordance only for an existing, unambiguous turn reference.</summary>
    public static InlineFileReference? MatchReferencedFile(TurnActivityItem item, IReadOnlyList<InlineFileReference> references)
    {
        if (references.Count == 0 || item.Kind is not (ActivityKind.FileEdit or ActivityKind.ReadOrSearch)) return null;
        if (item.ChangedFiles is { Count: > 0 } paths)
        {
            foreach (var path in paths)
                if (Match(path) is { } match) return match;
            return null;
        }
        return Match(item.Title);

        InlineFileReference? Match(string path)
        {
            if (!IsDisplayablePath(path)) return null;
            var bareName = path.IndexOfAny(['/', '\\', ':']) < 0;
            InlineFileReference? result = null;
            foreach (var file in references)
            {
                if (file.FullPath != path && (!bareName || file.FileName != path)) continue;
                if (result is not null && result.FullPath != file.FullPath) return null;
                result ??= file;
            }
            return result;
        }
    }

    private static bool IsDisplayablePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length <= MaximumPathCharacters &&
        !path.Any(c => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');
}
