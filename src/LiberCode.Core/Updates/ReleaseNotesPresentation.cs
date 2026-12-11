namespace LiberCode.Core.Updates;

/// <summary>Display policy for an already-selected release's existing Markdown.</summary>
public static class ReleaseNotesPresentation
{
    public static string VisibleMarkdown(string notes)
    {
        // Hand-written LiberCode changelog sections (including any HTML or
        // code examples in them) aren't generated GitHub summary envelopes.
        if (!notes.StartsWith("**v", StringComparison.Ordinal) || notes.Length > 131_072)
            return notes;

        var lines = notes.Split('\n');
        var first = lines[0].TrimEnd('\r');
        var metadata = first.IndexOf("** · ", 3, StringComparison.Ordinal);
        if (metadata <= 3) return notes;
        var totals = first.AsSpan(metadata + 5);
        var from = totals.IndexOf(" from ", StringComparison.Ordinal);
        if (from <= 0 || !IsGeneratedCount(totals[..from], "change", "changes") ||
            !IsGeneratedCount(totals[(from + 6)..], "contributor", "contributors"))
            return notes;

        var end = lines.Length - 1;
        while (end > 0 && string.IsNullOrWhiteSpace(lines[end])) end--;
        if (!lines[end].TrimEnd('\r').Equals("</details>", StringComparison.OrdinalIgnoreCase)) return notes;

        var hasHighlights = false;
        var hasFixes = false;
        for (var i = 1; i + 2 < end; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var leftTrimmed = line.AsSpan().TrimStart();
            // No attempt to infer state through fenced/indented examples or
            // nested details. Ambiguous notes keep their exact original bytes.
            if (leftTrimmed.StartsWith("```", StringComparison.Ordinal) ||
                leftTrimmed.StartsWith("~~~", StringComparison.Ordinal))
                return notes;
            if (line == "## Highlights") hasHighlights = true;
            if (line == "## Fixes") hasFixes = true;
            if (!line.Equals("<details>", StringComparison.OrdinalIgnoreCase)) continue;

            var summary = i + 1;
            while (summary < end && string.IsNullOrWhiteSpace(lines[summary])) summary++;
            if (!hasHighlights || !hasFixes ||
                !lines[summary].TrimEnd('\r').Equals("<summary>Full changelog</summary>", StringComparison.OrdinalIgnoreCase))
                return notes;

            // Only suppress a single final folded list. No HTML is parsed or
            // added to the Markdown (and no candidate links are rewritten).
            for (var j = summary + 1; j < end; j++)
            {
                var candidate = lines[j].AsSpan().Trim();
                if (candidate.StartsWith("<details", StringComparison.OrdinalIgnoreCase) ||
                    candidate.StartsWith("</details", StringComparison.OrdinalIgnoreCase))
                    return notes;
            }
            return string.Join('\n', lines, 0, i).TrimEnd('\r', '\n');
        }

        return notes;
    }

    private static bool IsGeneratedCount(ReadOnlySpan<char> label, string singular, string plural)
    {
        var space = label.IndexOf(' ');
        if (space <= 0) return false;
        var count = label[..space];
        if (count.Length > 1 && count[0] == '0') return false;
        foreach (var character in count)
            if (!char.IsAsciiDigit(character)) return false;
        return label[(space + 1)..].SequenceEqual(count.SequenceEqual("1") ? singular : plural);
    }
}
