using System.Text;
using LiberCode.Contracts;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Orchestration;

public sealed record ThreadFindHit(string TurnId, bool IsUser, int Occurrence, int Offset, int? ProgressIndex = null, int? AttachmentIndex = null,
    int? PlanActivityIndex = null, int? NativeSteerIndex = null, string? PlanItemId = null, bool IsPlanTitle = false)
{
    // A plan item has a stable identifier within its turn. Its activity
    // index and rendered offset may move while the same occurrence stays selected.
    public bool MatchesSameVisibleOccurrence(ThreadFindHit other) =>
        this == other || (PlanItemId is { Length: > 0 } id && id == other.PlanItemId &&
            TurnId == other.TurnId && IsPlanTitle == other.IsPlanTitle && Occurrence == other.Occurrence);
}

public static class ThreadFind
{
    // Attachment cards are atomic scroll targets. Match their displayed/accessibility
    // name once per card without using its path, MIME type, or file contents.
    public static IEnumerable<ThreadFindHit> AttachmentHits(string turnId, IReadOnlyList<MessageAttachment> attachments, string query,
        CancellationToken cancellation = default)
    {
        for (var index = 0; index < attachments.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Occurrences(attachments[index].Name, query).Any())
                yield return new(turnId, IsUser: true, Occurrence: 0, Offset: 0, AttachmentIndex: index);
        }
    }

    // Match only transcript text. In particular, the upstream find scope excludes
    // reasoning, tool bodies and output, private metadata, and progress checklist steps.
    public static IEnumerable<ThreadFindHit> TranscriptHits(string turnId, string user, string assistant,
        IReadOnlyList<TurnProgressMessage> progress, IReadOnlyList<TurnActivityItem> activities,
        IReadOnlyList<InlineFileReference> files, IReadOnlyList<MessageAttachment> attachments,
        IReadOnlyList<string> nativeSteerInputs, Func<string, string> translateMarkdown, string query,
        CancellationToken cancellation, bool webReferenceLinks = false, bool plainEqualsHeadings = false, bool plainThematicDividers = false,
        bool literalPre = false)
    {
        foreach (var match in AttachmentHits(turnId, attachments, query, cancellation))
            yield return match;
        var authoredSource = UserMessagePresentation.WithoutTrailingBlankLines(user);
        if (AuthoredContextLabelProjection.TryCreate(authoredSource, cancellation) is { } contextLabels)
        {
            foreach (var match in Blocks([contextLabels.Display], isUser: true))
                yield return match with { Offset = contextLabels.RawOccurrenceOffset(match.Offset) };
        }
        else if (AuthoredWebLinkProjection.TryCreate(authoredSource, cancellation) is { } webLinks)
        {
            foreach (var match in Blocks([webLinks.Display], isUser: true))
                yield return match with { Offset = webLinks.RawOccurrenceOffset(match.Offset) };
        }
        else if (AuthoredFileCodeProjection.TryCreate(authoredSource, cancellation) is { } fileCode)
        {
            foreach (var match in Blocks([fileCode.Display], isUser: true))
                yield return match with { Offset = fileCode.RawOccurrenceOffset(match.Offset) };
        }
        else
        {
            var authored = AuthoredStrikeProjection.TryCreate(authoredSource, cancellation);
            var hardBreaks = authored is null ? AuthoredHardBreakProjection.TryCreate(authoredSource, cancellation) : null;
            foreach (var match in Blocks([authored?.Display ?? hardBreaks?.Display ?? user], isUser: true))
                yield return authored is not null ? match with { Offset = authored.RawOccurrenceOffset(match.Offset) }
                    : hardBreaks is not null ? match with { Offset = hardBreaks.RawOccurrenceOffset(match.Offset) } : match;
        }
        for (var steer = 0; steer < nativeSteerInputs.Count; steer++)
            foreach (var match in Blocks([nativeSteerInputs[steer]], isUser: true, steer: steer))
                yield return match;

        var activityIndex = 0;
        for (var index = 0; index < progress.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var note = progress[index];
            if (string.IsNullOrWhiteSpace(note.Markdown)) continue;
            foreach (var match in PlansUntil(Math.Clamp(note.AfterActivityCount, activityIndex, activities.Count)))
                yield return match;
            foreach (var match in Blocks(VisibleMarkdownBlocks(translateMarkdown(note.Markdown), files, cancellation), progress: index))
                yield return match;
        }
        foreach (var match in PlansUntil(activities.Count))
            yield return match;
        // The opted-in whole reply uses precisely the native monospace layout,
        // rather than searching markup wrappers the user cannot see.
        var assistantBlocks = literalPre && PlainPreTranscript.TryRead(assistant, out var pre)
            ? new[] { pre } : VisibleMarkdownBlocks(assistant, files, cancellation,
                webReferenceLinks ? ReadWebReferenceLinks(assistant, cancellation) : null, plainEqualsHeadings, plainThematicDividers);
        foreach (var match in Blocks(assistantBlocks))
            yield return match;

        IEnumerable<ThreadFindHit> PlansUntil(int end)
        {
            for (; activityIndex < end; activityIndex++)
            {
                cancellation.ThrowIfCancellationRequested();
                var activity = activities[activityIndex];
                // The visible heading and literal body are separate native targets.
                if (activity.Kind != ActivityKind.Plan || activity.Plan is not { HasProposal: true, ProposedMarkdown: { } proposal })
                    continue;
                var display = ProviderPlanDisplay.Analyze(proposal, cancellation);
                if (display.Title is { } title)
                    foreach (var match in Blocks([title], plan: activityIndex, planItemId: activity.Id, isPlanTitle: true))
                        yield return match;
                foreach (var match in Blocks([display.Body], plan: activityIndex, planItemId: activity.Id))
                    yield return match;
            }
        }

        IEnumerable<ThreadFindHit> Blocks(IEnumerable<string> blocks, bool isUser = false, int? progress = null,
            int? plan = null, int? steer = null, string? planItemId = null, bool isPlanTitle = false)
        {
            var occurrence = 0;
            var blockOffset = 0;
            foreach (var block in blocks)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (var (offset, _) in MatchLayoutText(block, query, ordinaryProse: isUser))
                {
                    cancellation.ThrowIfCancellationRequested();
                    yield return new(turnId, isUser, occurrence++, blockOffset + offset, ProgressIndex: progress,
                        PlanActivityIndex: plan, NativeSteerIndex: steer, PlanItemId: planItemId, IsPlanTitle: isPlanTitle);
                }
                blockOffset += block.Length + 1;
            }
        }
    }

    public static string VisibleMarkdown(string source, IReadOnlyList<InlineFileReference>? files = null) =>
        string.Join('\n', VisibleMarkdownBlocks(source, files));

    // The order and boundaries mirror the renderer's selectable text blocks.
    // This keeps ordinal matches aligned with highlighting and scroll targets.
    public static IEnumerable<string> VisibleMarkdownBlocks(string source, IReadOnlyList<InlineFileReference>? files = null,
        CancellationToken cancellation = default, WebReferenceLinks? webReferences = null, bool plainEqualsHeadings = false, bool plainThematicDividers = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(source)) yield break;
        plainEqualsHeadings &= !source.Contains('<');
        plainThematicDividers &= !source.Contains('<');
        var lines = SplitLines(MaskMarkdownFrontmatter(source, cancellation));
        if (webReferences is not null)
            foreach (var line in webReferences.DefinitionLines)
                if ((uint)line < (uint)lines.Length) lines[line] = "";
        for (var row = 0; row < lines.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = lines[row].Trim();
            if (line.Length == 0)
            {
                row++;
                continue;
            }

            if (ReadFenceBlock(lines, ref row, cancellation) is { } fence)
            {
                yield return fence.Text;
            }
            else if (TryReadNativeDisplayMath(lines, row, out var tex, out var next))
            {
                yield return tex;
                row = next;
            }
            else if (TryReadCodexArtifactCard(lines[row], 0, out var artifact))
            {
                yield return artifact.CopyLabel;
                row++;
            }
            else if (ReadInsight(lines, ref row, cancellation) is { } insight)
            {
                foreach (var paragraph in insight)
                    yield return paragraph.Text;
            }
            else if (ReadGithubAlert(lines, ref row, cancellation) is { } alert)
            {
                foreach (var block in alert.Blocks)
                    yield return block.Literal ? block.Text : VisibleInline(block.Text, files, cancellation, inert: true);
            }
            else if (IsTableStart(lines, row))
            {
                var header = SplitCells(lines[row]);
                foreach (var cell in header) yield return VisibleInline(cell, files, cancellation, tableBreaks: true);
                row += 2; // The alignment/separator row isn't rendered.
                while (row < lines.Length && lines[row].Contains('|') && SplitCells(lines[row]) is { Length: > 0 } cells)
                {
                    cancellation.ThrowIfCancellationRequested();
                    for (var column = 0; column < header.Length; column++)
                        yield return column < cells.Length ? VisibleInline(cells[column], files, cancellation, tableBreaks: true) : "";
                    row++;
                }
            }
            else if (ReadNativeListItem(lines, ref row, cancellation) is { } item)
            {
                foreach (var part in item.Blocks)
                {
                    cancellation.ThrowIfCancellationRequested();
                    yield return part.FenceLanguage is null ? VisibleInline(part.Text, files, cancellation) : part.Text;
                }
            }
            else if (plainThematicDividers && IsPlainThematicDivider(lines, row))
                row++;
            else if (plainEqualsHeadings && TryReadPlainEqualsHeading(lines, row, out var title, out var afterTitle))
            {
                yield return title;
                row = afterTitle;
            }
            else if (HeadingLevel(line) is var level && level > 0)
            {
                yield return VisibleInline(line[(level + 1)..], files, cancellation, webReferences: webReferences);
                row++;
            }
            else if (TryReadStandaloneImage(line, out _, out _))
            {
                row++;
            }
            else
            {
                var block = new StringBuilder(line);
                while (++row < lines.Length && !string.IsNullOrWhiteSpace(lines[row]) && !IsFenceBlockStart(lines[row]) &&
                       !TryReadNativeDisplayMath(lines, row, out _, out _) &&
                       !TryReadCodexArtifactCard(lines[row], 0, out _) &&
                       !IsGithubAlertStart(lines, row) &&
                       HeadingLevel(lines[row].Trim()) == 0 && ListMarker(lines[row]) is null && !IsTableStart(lines, row) &&
                       !TryReadStandaloneImage(lines[row].Trim(), out _, out _))
                {
                    cancellation.ThrowIfCancellationRequested();
                    block.Append('\n').Append(lines[row].Trim());
                }
                var paragraph = block.ToString();
                var literalExponent = paragraph == source && (files is null or { Count: 0 })
                    ? LiteralNumericExponentOffset(paragraph) : null;
                yield return VisibleInline(paragraph, files, cancellation, webReferences: webReferences,
                    literalExponent: literalExponent);
            }
        }
    }

    private static string VisibleInline(string source, IReadOnlyList<InlineFileReference>? files, CancellationToken cancellation,
        bool inert = false, WebReferenceLinks? webReferences = null, bool tableBreaks = false, int? literalExponent = null)
    {
        if (source.AsSpan().IndexOfAny("`*[<~\\$") < 0 && !source.Contains(CodexCitationPrefix, StringComparison.Ordinal)) return source;
        var text = new StringBuilder(source.Length);
        AppendVisibleInline(text, source, files, cancellation, inert, webReferences, tableBreaks, literalExponent);
        return text.ToString();
    }

    private static void AppendVisibleInline(StringBuilder text, string line, IReadOnlyList<InlineFileReference>? files,
        CancellationToken cancellation, bool inert, WebReferenceLinks? webReferences, bool tableBreaks, int? literalExponent)
    {
        for (var i = 0; i < line.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            // Match the order used by the timeline renderer: never parse
            // nested Markdown inside displayed code, bold, or a link label.
            if (tableBreaks && TryReadTableLineBreak(line, i, out var breakEnd))
            {
                text.Append('\n');
                i = breakEnd;
            }
            else if (ChatWebUrls.EndOfInertTag(line, i) is var tagEnd && tagEnd > i)
            {
                text.Append(line, i, tagEnd - i);
                i = tagEnd;
            }
            else if (TryReadInlineCode(line, i, out var code, out var codeEnd))
            {
                text.Append(code);
                i = codeEnd;
            }
            else if (i == literalExponent)
            {
                text.Append("**");
                i += 2;
            }
            else if (line.AsSpan(i).StartsWith("**", StringComparison.Ordinal) &&
                     line.IndexOf("**", i + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > i + 2)
            {
                text.Append(line, i + 2, boldEnd - i - 2);
                i = boldEnd + 2;
            }
            else if (TryReadStrike(line, i, out var strike, out var strikeEnd))
            {
                text.Append(strike);
                i = strikeEnd;
            }
            else if (!inert && TryReadInlineImage(line, i, out var imageAlt, out _, out var imageEnd))
            {
                text.Append(imageAlt);
                i = imageEnd;
            }
            else if (!inert && TryReadInlineLink(line, i, out var link))
            {
                var reference = ResolveEditorCitation(link.Destination, files) ??
                    ResolveChatFileReference(link.Destination, files, out _);
                if (reference is not null) text.Append(FileReferenceLabel(reference));
                else text.Append(link.Label);
                i = link.End;
            }
            else if (!inert && webReferences is not null && webReferences.TryReadLink(line, i, out var webReference))
            {
                text.Append(webReference.Label);
                i = webReference.End;
            }
            else if (!inert && TryReadCodexFileCitation(line, i, out var citation))
            {
                var citedFile = ResolveCodexFileCitation(citation, files);
                text.Append(citedFile is null ? citation.Label : FileReferenceLabel(citedFile));
                i = citation.End;
            }
            else if (!inert && TryReadCodexFollowUp(line, i, out var followUpLabel, out var followUpEnd))
            {
                foreach (var run in CodexFollowUpLabelRuns(followUpLabel)) text.Append(run.Text);
                i = followUpEnd;
            }
            else if (!inert && ChatWebUrls.TryReadBare(line, i, out var bareEnd, out _))
            {
                text.Append(line, i, bareEnd - i);
                i = bareEnd;
            }
            else if (TryReadWindowsProsePath(line, i, out var windowsPath, out var windowsEnd))
            {
                text.Append(windowsPath);
                i = windowsEnd;
            }
            else if (!inert && TryReadNativeMath(line, i, out var math))
            {
                text.Append(math.Tex);
                i = math.End;
            }
            else if (!inert && TryReadMathProseEscape(line, i, out var mathText, out var mathEnd))
            {
                text.Append(mathText);
                i = mathEnd;
            }
            else if (TryReadProseEmphasisEscape(line, i, out var escaped))
            {
                text.Append(escaped);
                i += 2;
            }
            else
            {
                text.Append(line[i++]);
            }
        }
    }

    public static IEnumerable<int> Occurrences(string text, string query)
    {
        if (query.Length == 0 || text.Length < query.Length) yield break;
        var haystack = Fold(text);
        var needle = Fold(query);
        for (var position = 0; position <= haystack.Length - needle.Length;)
        {
            var index = haystack.IndexOf(needle, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            var end = index + needle.Length;
            // Layout offsets are UTF-16, but neither edge may bisect a displayed scalar.
            if (BisectsSurrogatePair(text, index) || BisectsSurrogatePair(text, end))
            {
                position = index + 1;
                continue;
            }
            yield return index;
            position = end;
        }
    }

    private static bool BisectsSurrogatePair(string text, int offset) =>
        offset > 0 && offset < text.Length && char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]);

    // An embedded link occupies one layout character even when its visible
    // label has several characters. Match the label, then map back to that slot.
    public static IEnumerable<(int Offset, int Length)> LayoutOccurrences(string layoutText, string query,
        IReadOnlyList<(int Offset, string Label)>? inlineLabels, bool ordinaryProse = false)
    {
        if (inlineLabels is not { Count: > 0 })
        {
            foreach (var span in MatchLayoutText(layoutText, query, ordinaryProse)) yield return span;
            yield break;
        }

        var expanded = new StringBuilder(layoutText.Length);
        var positions = new List<int>(layoutText.Length);
        var next = 0;
        for (var index = 0; index < layoutText.Length; index++)
        {
            if (next < inlineLabels.Count && inlineLabels[next].Offset == index)
            {
                var label = inlineLabels[next++].Label;
                expanded.Append(label);
                for (var i = 0; i < label.Length; i++) positions.Add(index);
            }
            else
            {
                expanded.Append(layoutText[index]);
                positions.Add(index);
            }
        }
        foreach (var (offset, length) in MatchLayoutText(expanded.ToString(), query, ordinaryProse))
            yield return (positions[offset], positions[offset + length - 1] - positions[offset] + 1);
    }

    private static IEnumerable<(int Offset, int Length)> MatchLayoutText(string text, string query, bool ordinaryProse)
    {
        if (!ordinaryProse || !text.Contains('\n'))
        {
            foreach (var offset in Occurrences(text, query)) yield return (offset, query.Length);
            yield break;
        }

        // Prose projects LF and CRLF as one matching space. Keep a boundary
        // table so painting still addresses unmodified UTF-16 layout text.
        var normalized = new StringBuilder(text.Length);
        var rawBoundaries = new List<int>(text.Length) { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
                c = '\n';
            }
            normalized.Append(c == '\n' ? ' ' : c);
            rawBoundaries.Add(i + 1);
        }

        foreach (var offset in Occurrences(normalized.ToString(), query))
        {
            var raw = rawBoundaries[offset];
            yield return (raw, rawBoundaries[offset + query.Length] - raw);
        }
    }

    // Fold only one UTF-16 unit to one unit: offsets still address the displayed text.
    private static string Fold(string text) => text.Replace('’', '\'').Replace('‘', '\'')
        .Replace('“', '"').Replace('”', '"').Replace('ς', 'σ').Replace('İ', 'i');
}
