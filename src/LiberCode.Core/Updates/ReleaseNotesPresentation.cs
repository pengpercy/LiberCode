namespace LiberCode.Core.Updates;

/// <summary>Display policy for an already-selected release's existing Markdown.</summary>
public static partial class ReleaseNotesPresentation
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
        if (from <= 0 || !IsGeneratedCount(totals[..from], "change", "changes")) return notes;
        var contributors = totals[(from + 6)..];
        // Some existing releases use "1 contributors". Older clients accepted it
        // with the legacy sections, not as evidence of a modern generated summary.
        var legacyContributorCount = contributors.SequenceEqual("1 contributors") &&
            totals[..from].EndsWith(" changes", StringComparison.Ordinal);
        if (!legacyContributorCount && !IsGeneratedCount(contributors, "contributor", "contributors")) return notes;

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
            var generated = hasHighlights && hasFixes ||
                !legacyContributorCount && HasModernGeneratedSummary(lines.AsSpan(1, i - 1));
            if (!generated ||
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

    // Current release notes use a bounded group of bold-label bullets with an
    // optional generated count footer; with no highlights, only a count remains.
    private static bool HasModernGeneratedSummary(ReadOnlySpan<string> lines)
    {
        var bullets = 0;
        var countLine = false;
        foreach (var source in lines)
        {
            var line = source.AsSpan().TrimEnd('\r');
            if (line.Trim().IsEmpty) continue;
            if (countLine) return false;
            if (line.StartsWith("- **", StringComparison.Ordinal))
            {
                var label = line[4..];
                var separator = label.IndexOf(".** ", StringComparison.Ordinal);
                if (separator <= 0 || label[(separator + 4)..].Trim().IsEmpty || ++bullets > 7) return false;
                continue;
            }

            const string footer = "### Plus ";
            if (bullets > 0 && line.StartsWith(footer, StringComparison.Ordinal) &&
                line.EndsWith(".", StringComparison.Ordinal) && IsModernGeneratedTotal(line[footer.Length..^1], footer: true))
                countLine = true;
            else if (bullets == 0 && line.Length > 5 && line.StartsWith("**", StringComparison.Ordinal) &&
                line.EndsWith(".**", StringComparison.Ordinal) && IsModernGeneratedTotal(line[2..^3], footer: false))
                countLine = true;
            else return false;
        }
        return bullets > 0 || countLine;
    }

    private static bool IsModernGeneratedTotal(ReadOnlySpan<char> label, bool footer)
    {
        var space = label.IndexOf(' ');
        if (space <= 0) return false;
        var count = label[..space];
        if (count[0] == '0') return false;
        foreach (var character in count)
            if (!char.IsAsciiDigit(character)) return false;

        var category = label[(space + 1)..];
        if (footer)
        {
            if (!category.StartsWith("more ", StringComparison.Ordinal)) return false;
            category = category[5..];
        }
        return count.SequenceEqual("1")
            ? category is "bug fix" or "performance improvement"
            : category is "bug fixes" or "performance improvements" or "bug fixes and performance improvements";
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
